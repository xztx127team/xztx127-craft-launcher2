using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views.Tools;

public partial class WindowPinTool : UserControl
{
    private sealed record WindowRow(KnownWindowInfo Window, WindowPinMode Mode)
    {
        public string ProcessLabel => Window.UsesProcessTitle ? $"PID {Window.Pid}" : $"{Window.ProcessName} · PID {Window.Pid}";
        public string ModeLabel => DescribeMode(Mode);
        public string AccessibleName => $"{Window.Title} · {ProcessLabel} · {ModeLabel}";
    }

    private readonly ConfigService _config;
    private readonly bool _persistent;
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
        _persistent = persistent;
        if (persistent) Force.SetResourceReference(ContentControl.ContentProperty, "Str_Pin_Permanent");
        _modeTimer.Tick += RefreshChangedModes;
    }

    private static string DescribeMode(WindowPinMode mode) => mode switch
    {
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
                includeLauncher: _persistent, includeMinimized: _persistent));
            if (revision != _revision) return;
            _windows = windows.Select(w => new WindowRow(w, WindowPinService.GetMode(w))).ToArray();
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
        Force.IsEnabled = ready && mode.HasValue && (mode != WindowPinMode.Forced || (_persistent && Rows.SelectedItem is WindowRow row && !WindowPinService.IsRemembered(row.Window)));
        Unpin.IsEnabled = ready && mode.HasValue && mode != WindowPinMode.Off;
        RefreshButton.IsEnabled = ready;
    }

    private async void PinClicked(object sender, RoutedEventArgs e) => await ApplyAsync(WindowPinMode.On);
    private async void ForceClicked(object sender, RoutedEventArgs e) => await ApplyAsync(WindowPinMode.Forced);
    private async void UnpinClicked(object sender, RoutedEventArgs e) => await ApplyAsync(WindowPinMode.Off);

    private async Task ApplyAsync(WindowPinMode mode)
    {
        if (_applying || Rows.SelectedItem is not WindowRow row) return;
        _applying = true;
        UpdateActions();
        try
        {
            var result = await WindowPinService.ApplyAsync(row.Window, mode, _persistent);
            if (!IsLoaded) return;
            var message = result switch
            {
                WindowPinResult.Applied => DescribeMode(mode),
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

    private async void GamePinClicked(object sender, RoutedEventArgs e)
    {
        bool previous = _config.Config.ForceGameWindowsOnTop;
        _config.Config.ForceGameWindowsOnTop = PinGames.IsChecked == true;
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
