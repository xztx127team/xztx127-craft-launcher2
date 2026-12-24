using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views.Tools;

public partial class WindowPinTool : UserControl
{
    private sealed record WindowRow(KnownWindowInfo Window, WindowPinMode Mode, bool Remembered)
    {
        public string ProcessLabel => Window.UsesProcessTitle ? $"PID {Window.Pid}" : $"{Window.ProcessName} · PID {Window.Pid}";
        public string ModeLabel => Remembered && Mode == WindowPinMode.Forced ? "永久置顶" : DescribeMode(Mode);
        public string AccessibleName => $"{Window.Title} · {ProcessLabel} · {ModeLabel}";
    }

    private readonly ConfigService _config;
    private readonly DispatcherTimer _modeTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(2)
    };
    private Window? _host;
    private IReadOnlyList<WindowRow> _windows = Array.Empty<WindowRow>();
    private int _revision;
    private bool _reading;
    private bool _applying;

    public WindowPinTool(ConfigService config, bool persistent = false)
    {
        _config = config;
        InitializeComponent();

        _modeTimer.Tick += RefreshChangedModes;
    }

    private static string DescribeMode(WindowPinMode mode) => mode switch
    {
        WindowPinMode.Blocked => "永久取消置顶",
        WindowPinMode.Forced => Loc.T("Str_WindowPin_Forced", "强制置顶"),
        WindowPinMode.On => Loc.T("Str_WindowPin_Pinned", "已置顶"),
        _ => Loc.T("Str_WindowPin_Normal", "普通")
    };

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _host = Window.GetWindow(this);
        if (_host != null) _host.Activated += HostActivated;
        LocalizationService.LanguageChanged += RefreshLanguage;
        _modeTimer.Start();
        PinGames.IsChecked = _config.Config.ForceGameWindowsOnTop;
        await RefreshAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        LocalizationService.LanguageChanged -= RefreshLanguage;
        _modeTimer.Stop();
        if (_host != null) _host.Activated -= HostActivated;
        _host = null;
        _revision++;
        _reading = false;
    }

    private async void RefreshLanguage()
    {
        ShowFeedback("");
        await RefreshAsync();
    }

    private async void HostActivated(object? sender, EventArgs e)
    {
        if (IsVisible && !_reading && !_applying) await RefreshAsync();
    }

    private async void RefreshChangedModes(object? sender, EventArgs e)
    {
        if (!IsVisible || _host?.IsActive != true || _reading || _applying) return;
        // A background app can toggle topmost without changing the foreground window.
        // Keep keyboard focus and scroll position intact when the snapshot is still current.
        if (_windows.Any(row => WindowPinService.GetMode(row.Window) != row.Mode))
            await RefreshAsync();
    }

    private async void RefreshClicked(object sender, RoutedEventArgs e)
    {
        ShowFeedback("");
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        int revision = ++_revision;
        _reading = true;
        UpdateActions();
        if (_windows.Count == 0)
        {
            Empty.SetResourceReference(TextBlock.TextProperty, "Str_Common_Loading");
            Empty.Visibility = Visibility.Visible;
        }
        try
        {
            var windows = await Task.Run(() => WindowPinService.ReadWindows(
                includeLauncher: true, includeMinimized: true));
            if (revision != _revision) return;
            _windows = windows.Select(w => new WindowRow(w, WindowPinService.GetMode(w), WindowPinService.IsRemembered(w))).ToArray();
            FilterRows();
        }
        catch (Exception ex)
        {
            if (revision != _revision) return;
            _windows = Array.Empty<WindowRow>();
            FilterRows();
            ShowFeedback(Loc.T("Str_Status_Failed", "失败") + " · " + ex.Message);
        }
        finally
        {
            if (revision == _revision)
            {
                _reading = false;
                Empty.SetResourceReference(TextBlock.TextProperty, "Str_WindowPin_Empty");
                UpdateActions();
            }
        }
    }

    private void QueryChanged(object sender, TextChangedEventArgs e)
    {
        if (Rows != null) FilterRows();
    }

    private void FilterRows()
    {
        var previous = (Rows.SelectedItem as WindowRow)?.Window;
        var query = Query.Text.Trim();
        var filtered = _windows.Where(row =>
            row.Window.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || row.Window.ProcessName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || row.Window.Pid.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal))
            .ToArray();
        Rows.ItemsSource = filtered;
        if (previous != null)
        {
            Rows.SelectedItem = filtered.FirstOrDefault(row =>
                row.Window.Handle == previous.Handle && row.Window.Pid == previous.Pid &&
                row.Window.ThreadId == previous.ThreadId && row.Window.WindowClass == previous.WindowClass);
            if (Rows.SelectedItem != null) Rows.ScrollIntoView(Rows.SelectedItem);
        }
        Empty.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateActions();
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateActions();

    private void UpdateActions()
    {
        if (Unpin == null) return;
        bool ready = !_reading && !_applying;
        var mode = (Rows.SelectedItem as WindowRow)?.Mode;
        Pin.IsEnabled = ready && mode.HasValue && mode != WindowPinMode.On;
        Force.IsEnabled = ready && mode.HasValue;
        Permanent.IsEnabled = ready && mode.HasValue;
        PermanentForce.IsEnabled = ready;
        NeverPin.IsEnabled = ready && mode.HasValue && mode != WindowPinMode.Blocked;
        if (mode == WindowPinMode.Blocked) Unpin.Content = "解除不置顶规则";
        else Unpin.SetResourceReference(ContentControl.ContentProperty, "Str_WindowPin_Unpin");
        Unpin.IsEnabled = ready && mode.HasValue && mode != WindowPinMode.Off;
        RefreshButton.IsEnabled = ready;
    }

    private async void PinClicked(object sender, RoutedEventArgs e) => await ApplyAsync(WindowPinMode.On);
    private async void ForceClicked(object sender, RoutedEventArgs e) => await ApplyAsync(WindowPinMode.Forced, elevate: true);
    private async void PermanentClicked(object sender,RoutedEventArgs e) =>
        await ApplyAsync(WindowPinMode.Forced, remember:true, elevate:PermanentForce.IsChecked==true);
    private async void NeverPinClicked(object sender, RoutedEventArgs e) =>
        await ApplyAsync(WindowPinMode.Blocked, remember: true);
    private async void UnpinClicked(object sender, RoutedEventArgs e) => await ApplyAsync(WindowPinMode.Off);

    private async Task ApplyAsync(WindowPinMode mode, bool remember=false, bool elevate=false)
    {
        if (_applying || Rows.SelectedItem is not WindowRow row) return;
        _applying = true;
        UpdateActions();
        try
        {
            if (elevate && !MessageBoxDialog.ShowDangerConfirm(
                $"{row.Window.Title}  ·  PID {row.Window.Pid}\n将请求管理员权限维护此窗口的置顶状态。该窗口可能遮挡其它操作，按 F3 可取消。",
                "确认强制置顶", "取消", "确认强制置顶")) return;
            var result = await WindowPinService.ApplyAsync(row.Window, mode, remember, elevate);
            if (!IsLoaded) return;
            var message = result switch
            {
                WindowPinResult.Applied => remember && mode == WindowPinMode.Forced ? "已永久置顶" : DescribeMode(mode),
                WindowPinResult.Gone => Loc.T("Str_WindowPin_Gone", "此窗口已关闭，请选择其他窗口。"),
                WindowPinResult.Denied => Loc.T("Str_WindowPin_Denied", "Windows 拒绝访问此窗口。"),
                _ => Loc.T("Str_WindowPin_Failed", "无法更改窗口置顶状态，请刷新后重试。")
            };
            ShowFeedback($"{row.Window.Title} · {message}");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            if (IsLoaded) ShowFeedback(Loc.T("Str_WindowPin_Failed", "无法更改窗口置顶状态，请刷新后重试。") + " " + ex.Message);
        }
        finally
        {
            _applying = false;
            UpdateActions();
        }
    }

    private static bool ConfirmPin(string target) => MessageBoxDialog.ShowDangerConfirm(
        target + "\n" + Loc.T("Str_DesktopPin_Risk", "置顶可能遮住其他窗口及其操作按钮。"),
        Loc.T("Str_DesktopPin_RiskTitle", "确认窗口置顶"), Loc.T("Str_Common_Cancel", "取消"), Loc.T("Str_DesktopPin_Continue", "继续置顶"));

    private async void GamePinClicked(object sender, RoutedEventArgs e)
    {
        bool previous = _config.Config.ForceGameWindowsOnTop;
        bool enable = PinGames.IsChecked == true;
        if (enable && !previous && !ConfirmPin(Loc.T("Str_WindowPin_Game", "游戏窗口")))
        {
            PinGames.IsChecked = previous;
            return;
        }
        _config.Config.ForceGameWindowsOnTop = enable;
        try { _config.Save(); }
        catch (Exception ex)
        {
            _config.Config.ForceGameWindowsOnTop = previous;
            PinGames.IsChecked = previous;
            ShowFeedback(Loc.T("Str_Cs_Save_Failed", "保存失败") + " · " + ex.Message);
            return;
        }
        await RefreshAsync();
    }

    private void ShowFeedback(string message)
    {
        Feedback.Text = message;
        Feedback.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (message.Length > 0 && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(Feedback)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
