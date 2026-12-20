using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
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
            Activated -= OnHolidayActivated;
            LocalizationService.LanguageChanged -= RefreshHoliday;
            ConfigService.Saved -= RefreshHoliday;
        };
        NotificationToastStack.SizeChanged += (_, _) => PositionHolidayCard();
        ReminderPanel.IsVisibleChanged += (_, _) => PositionHolidayCard();
        ReminderPanel.SizeChanged += (_, _) => PositionHolidayCard();
        AppBodyGrid.SizeChanged += (_, _) => PositionHolidayCard();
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
        double bottom = Math.Max(72, Math.Max(Occupied(NotificationToastStack), Occupied(ReminderPanel)));
        HolidayCard.MaxHeight = Math.Max(80, AppBodyGrid.ActualHeight - Math.Min(bottom, Math.Max(72, AppBodyGrid.ActualHeight - 190)) - 16);
        HolidayCard.MaxWidth = Math.Max(120, AppBodyGrid.ActualWidth - 36);
        HolidayPlayHost.Width = Math.Clamp(HolidayCard.MaxWidth - 44, 110, 308);
        HolidayCard.Margin = new Thickness(12, 8, 20, Math.Min(bottom, Math.Max(72, AppBodyGrid.ActualHeight - 190)));
    }

    private void OnHolidayActivated(object? sender, EventArgs args) => RefreshHoliday();

    private void RefreshHoliday()
    {
        var candidates = HolidayCalendar.OnDate(DateTime.Today);
        var holiday = _trialHoliday ?? candidates.Select(id => HolidayCalendar.Entries.FirstOrDefault(entry => entry.Id == id))
            .FirstOrDefault(entry => entry != null && !_dismissedHolidays.Contains(entry.Id)
                && HolidayCalendar.Allowed(entry, ConfigService.Config));
        if (_holiday != holiday)
        {
            HolidayPlayHost.Visibility = Visibility.Collapsed;
            HolidayPlayHost.Content = null;
        }
        _holiday = holiday;
        HolidayCard.Visibility = holiday == null ? Visibility.Collapsed : Visibility.Visible;
        if (holiday != null) { PositionHolidayCard(); UpdateHolidayEntry(); }
    }

    private void UpdateHolidayEntry()
    {
        if (_holiday is not { } item) return;
        bool open = HolidayPlayHost.Visibility == Visibility.Visible;
        HolidayCaption.Text = item.Name + " · " + (open ? HolidayRound.T("收起","Fold") : HolidayRound.T("开玩","Play"));
        HolidayAction.ToolTip = HolidayCaption.Text;
        AutomationProperties.SetName(HolidayAction, HolidayCaption.Text);
        HolidayArt.Show(item.Id, 1, false);
    }

    private void PlayHoliday_Click(object sender, RoutedEventArgs e)
    {
        if (_holiday == null) return;
        if (HolidayPlayHost.Visibility == Visibility.Visible)
            HolidayPlayHost.Visibility = Visibility.Collapsed;
        else
        {
            HolidayPlayHost.Content ??= new HolidayGameCard(_holiday);
            HolidayPlayHost.Visibility = Visibility.Visible;
        }
        UpdateHolidayEntry();
    }

    private async void HolidayPreferences_Click(object sender, RoutedEventArgs e) => await OpenHolidaySettingsAsync();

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
        if (_trialHoliday != null) _trialHoliday = null;
        else if (_holiday is { } holiday) _dismissedHolidays.Add(holiday.Id);
        HolidayPlayHost.Visibility = Visibility.Collapsed;
        HolidayPlayHost.Content = null;
        RefreshHoliday();
    }

    private async void HolidayHelp_Click(object sender, RoutedEventArgs e)
    {
        var id = _holiday?.Id;
        var choice = MessageBoxDialog.ShowThreeChoice(Loc.T("Str_Festive_Notice", ""), Loc.T("Str_Festive_Help", ""),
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
        HolidayPlayHost.Content = new HolidayGameCard(trial);
        HolidayPlayHost.Visibility = Visibility.Visible;
        UpdateHolidayEntry();
    }
}
