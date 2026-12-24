using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private sealed class HolidayDesktopWindow : Window, IGlobalWindowTreatmentExempt
    {
        internal HolidayDesktopWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowInTaskbar = ShowActivated = false;
            Topmost = true;
            SizeChanged += (_,_) => Anchor();
        }

        internal void Anchor()
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 16;
            Top = area.Bottom - ActualHeight - 16;
        }
    }

    private HolidayDesktopWindow? _holidayDesktop;
    private bool _holidayFolded;
    private LauncherHoliday? _holiday;
    private LauncherHoliday? _trialHoliday;
    private readonly HashSet<string> _dismissedHolidays = new();

    private void InitializeHolidayCard()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        void RefreshDate()
        {
            var now = DateTime.Now;
            timer.Interval = now.Date.AddDays(1) - now + TimeSpan.FromSeconds(1);
            RefreshHoliday();
        }
        timer.Tick += (_, _) => RefreshDate();
        Activated += OnHolidayActivated;
        LocalizationService.LanguageChanged += RefreshHoliday;
        ConfigService.Saved += RefreshHoliday;
        Closed += (_, _) =>
        {
            timer.Stop();
            CloseHolidayDesktop();
            Activated -= OnHolidayActivated;
            LocalizationService.LanguageChanged -= RefreshHoliday;
            ConfigService.Saved -= RefreshHoliday;
        };
        NotificationToastStack.SizeChanged += (_, _) => PositionHolidayCard();
        ReminderPanel.IsVisibleChanged += (_, _) => PositionHolidayCard();
        ReminderPanel.SizeChanged += (_, _) => PositionHolidayCard();
        AppBodyGrid.SizeChanged += (_, _) => PositionHolidayCard();
        DpiChanged += (_,_) => PositionHolidayCard();
        RefreshDate();
        timer.Start();
        if (App.StartupArgs.HolidayPreview is { } id)
        {
            var first = id == "all" ? HolidayCalendar.Entries[0] : HolidayCalendar.Entries.FirstOrDefault(h => h.Id == id);
            if (first != null) PreviewHoliday(first);
        }
    }

    private void PositionHolidayCard()
    {
        if (HolidayCard == null || _holiday == null) return;
        static double Occupied(FrameworkElement element) =>
            element.IsVisible && element.ActualHeight > 0 && element.HorizontalAlignment == HorizontalAlignment.Right &&
            element.VerticalAlignment == VerticalAlignment.Bottom ? element.Margin.Bottom + element.ActualHeight + 8 : 0;
        var desktop = _holidayDesktop;
        var dpi = VisualTreeHelper.GetDpi((Visual?)desktop ?? this);
        var area = SystemParameters.WorkArea;
        double bottom = desktop == null
            ? Math.Min(Math.Max(72,Math.Max(Occupied(NotificationToastStack),Occupied(ReminderPanel))),Math.Max(72,AppBodyGrid.ActualHeight-190))
            : 0;
        double roomWidth = desktop == null ? AppBodyGrid.ActualWidth-36 : area.Width-32;
        double roomHeight = desktop == null ? AppBodyGrid.ActualHeight-bottom-16 : area.Height-32;
        int pixels = Math.Clamp(ConfigService.Config.HolidayCardPixels,320,1000);
        double width = Math.Min(pixels/dpi.DpiScaleX,Math.Max(100,roomWidth));
        double height = Math.Min(Math.Min(1000,pixels*1.7)/dpi.DpiScaleY,Math.Max(80,roomHeight));
        // Preserve usable controls on high-DPI displays. Both axes have a hard physical-pixel ceiling.
        double scale = Math.Min(1,width/340);
        HolidayCard.LayoutTransform = scale < 1 ? new ScaleTransform(scale,scale) : Transform.Identity;
        HolidayCard.MaxWidth = width/scale;
        HolidayCard.MaxHeight = height/scale;
        HolidayPlayHost.Width = Math.Max(110,HolidayCard.MaxWidth-50);
        HolidayCard.Margin = desktop == null ? new Thickness(12,8,20,bottom) : new Thickness(0);
        if (desktop != null)
        {
            desktop.MaxWidth = width;
            desktop.MaxHeight = height;
            desktop.Anchor();
        }
    }

    private void HolidaySize_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag } || !int.TryParse(tag,out int size)) return;
        ConfigService.Config.HolidayCardPixels = Math.Clamp(size,320,1000);
        PositionHolidayCard();
        try { ConfigService.Save(); }
        catch (Exception ex) { ToastService.ShowWarning(ex.Message); }
    }

    private void HolidayDesktop_Click(object sender, RoutedEventArgs e)
    {
        if (_holidayDesktop != null) { CloseHolidayDesktop(); return; }
        if (_holiday == null) return;
        // Reparent the same card so switching surfaces does not reset the game or duplicate timers.
        var window = new HolidayDesktopWindow { Title = _holiday.Name };
        _holidayDesktop = window;
        AppBodyGrid.Children.Remove(HolidayCard);
        window.Content = HolidayCard;
        HolidayDesktopToggle.Header = HolidayRound.T("移回启动器","Return to launcher");
        window.DpiChanged += (_,_) => PositionHolidayCard();
        window.Closed += (_,_) =>
        {
            if (window != _holidayDesktop) return;
            _holidayDesktop = null;
            window.Content = null;
            if (_isWindowClosed) return;
            AppBodyGrid.Children.Add(HolidayCard);
            HolidayDesktopToggle.Header = HolidayRound.T("显示在桌面右下角","Show on desktop");
            PositionHolidayCard();
        };
        try
        {
            PositionHolidayCard();
            window.Show();
            PositionHolidayCard();
        }
        catch (Exception ex)
        {
            CloseHolidayDesktop();
            ToastService.ShowWarning(ex.Message);
        }
    }

    private void CloseHolidayDesktop() => _holidayDesktop?.Close();

    private void HolidayFold_Click(object sender, RoutedEventArgs e)
    {
        _holidayFolded = true;
        HolidayPlayHost.Visibility = Visibility.Collapsed;
        UpdateHolidayEntry();
    }

    private void HolidayOptions_Click(object sender, RoutedEventArgs e)
    {
        if (HolidayCard.ContextMenu is not { } menu) return;
        menu.PlacementTarget = (Button)sender;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnHolidayActivated(object? sender, EventArgs args) => RefreshHoliday();

    private void RefreshHoliday()
    {
        var candidates = HolidayCalendar.OnDate(DateTime.Today);
        var holiday = _trialHoliday ?? candidates.Select(id => HolidayCalendar.Entries.FirstOrDefault(entry => entry.Id == id))
            .FirstOrDefault(entry => entry != null && !_dismissedHolidays.Contains(entry.Id)
                && HolidayCalendar.Allowed(entry, ConfigService.Config));
        bool changed = _holiday != holiday;
        if (changed)
        {
            _holidayFolded = false;
            HolidayPlayHost.Visibility = Visibility.Collapsed;
            HolidayPlayHost.Content = null;
        }
        _holiday = holiday;
        HolidayCard.Visibility = holiday == null ? Visibility.Collapsed : Visibility.Visible;
        if (holiday == null) { CloseHolidayDesktop(); return; }
        PositionHolidayCard();
        UpdateHolidayEntry();
    }

    private void UpdateHolidayEntry()
    {
        if (_holiday is not { } item) return;
        bool open = HolidayPlayHost.Visibility == Visibility.Visible;
        HolidayCaption.Text = item.Name + " · " + (open ? HolidayRound.T("收起","Fold") : HolidayRound.T("开玩","Play"));
        HolidayAction.ToolTip = HolidayCaption.Text;
        AutomationProperties.SetName(HolidayAction, HolidayCaption.Text);
        HolidayArt.Show(item.Id);
        HolidayFold.Visibility = _holidayFolded ? Visibility.Collapsed : Visibility.Visible;
        HolidayTip.Visibility = open || _holidayFolded ? Visibility.Collapsed : Visibility.Visible;
        HolidayScroll.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        HolidayArt.Width = _holidayFolded ? 38 : 48;
        HolidayTip.Text = HolidayRound.T("右键有更多功能 · 开玩后可在画面上右键设置。",
            "Right-click for more options. Open the scene and right-click to customize it.");
    }

    private void PlayHoliday_Click(object sender, RoutedEventArgs e)
    {
        if (_holiday == null) return;
        if (HolidayPlayHost.Visibility == Visibility.Visible)
            HolidayFold_Click(sender,e);
        else
        {
            OpenHolidayGame();
        }
        UpdateHolidayEntry();
    }

    private void OpenHolidayGame()
    {
        if (_holiday == null) return;
        _holidayFolded = false;
        HolidayPlayHost.Content ??= new HolidayGameCard(_holiday);
        HolidayPlayHost.Visibility = Visibility.Visible;
        ((HolidayGameCard)HolidayPlayHost.Content).ShowGuide();
        HolidayScroll.ScrollToTop();
    }

    private void HolidayControls_Click(object sender, RoutedEventArgs e)
    {
        if (_holiday == null) return;
        OpenHolidayGame();
        UpdateHolidayEntry();
        var card = (HolidayGameCard)HolidayPlayHost.Content;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (card.IsVisible && HolidayPlayHost.Content == card) card.ShowControls();
        }));
    }

    private async void HolidayPreferences_Click(object sender, RoutedEventArgs e)
    {
        if (_holidayDesktop != null) { CloseHolidayDesktop(); EnsureVisibleForDialog(); }
        await OpenHolidaySettingsAsync();
    }

    private void HideHolidayPermanently_Click(object sender, RoutedEventArgs e)
    {
        if (_holiday == null) return;
        var hidden = ConfigService.Config.HiddenHolidayIds ??= new();
        string id = _holiday.Id;
        if (!hidden.Contains(id))
        {
            hidden.Add(id);
            try { ConfigService.Save(); }
            catch (Exception error) { hidden.Remove(id); ToastService.ShowWarning(error.Message); return; }
        }
        _trialHoliday = null;
        RefreshHoliday();
        ToastService.ShowInfo("已隐藏，可在设置的节日菜单中恢复。");
    }

    private void HideHoliday_Click(object sender, RoutedEventArgs e)
    {
        if (_holiday is { } holiday) _dismissedHolidays.Add(holiday.Id);
        _trialHoliday = null;
        CloseHolidayDesktop();
        HolidayPlayHost.Visibility = Visibility.Collapsed;
        HolidayPlayHost.Content = null;
        RefreshHoliday();
    }

    private async void HolidayHelp_Click(object sender, RoutedEventArgs e)
    {
        if (_holidayDesktop != null) { CloseHolidayDesktop(); EnsureVisibleForDialog(); }
        var id = _holiday?.Id;
        var choice = MessageBoxDialog.ShowThreeChoice(HolidayWorkshop.Guide(id ?? "") + "\n\n" + Loc.T("Str_Festive_Notice", ""), Loc.T("Str_Festive_Help", ""),
            Loc.T("Str_Common_Cancel", "取消"), Loc.T("Str_Festive_Hide", ""), Loc.T("Str_Festive_OpenSettings", ""));
        if (choice == XclMessageResult.Yes) await OpenHolidaySettingsAsync();
        else if (choice == XclMessageResult.No && id == _holiday?.Id) HideHoliday_Click(sender, e);
    }

    internal async Task<bool?> OpenHolidaySettingsAsync()
    {
        var dialog = new HolidayPreferencesDialog(this);
        var result = await OverlayDialogService.ShowModalAsync(dialog);
        if (result == true) { _trialHoliday = null; _dismissedHolidays.Clear(); RefreshHoliday(); }
        if (dialog.Trial is { } trial) PreviewHoliday(trial);
        return result;
    }

    internal void PreviewHoliday(LauncherHoliday trial)
    {
        _trialHoliday = trial;
        RefreshHoliday();
        HolidayPlayHost.Content = null;
        OpenHolidayGame();
        UpdateHolidayEntry();
    }
}
