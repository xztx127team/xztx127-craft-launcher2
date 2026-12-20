using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private void PublishGameDiagnostic(XCL2.App.Models.GameProcessInfo process, string title, string description, Action show, bool showToast = true)
        => ReminderCenterService.Publish($"game-exit-{process.Pid}-{process.StartedAt.Ticks}", title,
            description, XCL2.App.Services.Loc.T("Str_Legacy_674554eb6d03b4e8", "查看诊断"), () => { show(); return Task.CompletedTask; }, showToast: showToast, kind: ToastService.ToastKind.Error);

    private void InitializeReminderCenter()
    {
        InitializeNotificationButtonGestures();
        ReminderCenterService.Changed += RefreshReminderBadge;
        ConfigService.Saved += RefreshReminderBadge;
        Closed += (_, _) =>
        {
            ReminderCenterService.Changed -= RefreshReminderBadge;
            ConfigService.Saved -= RefreshReminderBadge;
        };
        RefreshReminderBadge();
    }

    private void RefreshReminderBadge()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshReminderBadge)); return; }
        var count = ReminderCenterService.Items.Count;
        var unread = ReminderCenterService.UnreadCount;
        var visible = count > 0 && (ConfigService.Config.ShowReminderBadge || ReminderCenterService.Items.Any(item => item.OnRemoved != null && item.Action != null));
        ReminderBadgeButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        ReminderBadgeButton.Content = unread > 0 ? XCL2.App.Services.Loc.F("Str_Legacy_e7b0968382e962ab", "通知 · {0}", (unread)) : XCL2.App.Services.Loc.T("Str_Legacy_f1fee72b0c3849fa", "通知");
        ReminderBadgeButton.ToolTip = XCL2.App.Services.Loc.F("Str_Legacy_18d8df26ac4a2a5f", "{0} 条未读通知；收起的提示和操作按钮可在此查看", (unread));
        var cfg = ConfigService.Config;
        static void Place(FrameworkElement element, int corner)
        {
            element.HorizontalAlignment = corner is 0 or 2 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            element.VerticalAlignment = corner is 0 or 1 ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        }
        Place(ReminderBadgeButton, cfg.NotificationButtonCorner);
        Place(ReminderPanel, cfg.NotificationButtonCorner);
        Place(NotificationToastStack, cfg.NotificationBubbleCorner);
        var inset = Math.Clamp(cfg.NotificationButtonInset, 0, 90);
        var scale = Math.Clamp(cfg.NotificationButtonScale, 65, 180) / 100d;
        ReminderBadgeButton.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
        ReminderBadgeButton.Margin = new Thickness(inset, inset, inset + 64, inset);
        ApplyNotificationButtonLayout();
        var gap = inset + 44 * scale;
        ReminderPanel.Margin = new Thickness(12, gap, 20, gap);
        NotificationToastStack.Margin = new Thickness(16, 44, 20,
            cfg.NotificationBubbleCorner == cfg.NotificationButtonCorner ? gap + 10 : 20);
        PositionHolidayCard();
        if (ReminderPanel.Visibility == Visibility.Visible) RenderReminderCards();
    }

    public void OpenReminderCenter()
    {
        ToastService.ArchiveVisible();
        ReminderPanel.Visibility = Visibility.Visible;
        ReminderCenterService.MarkRead();
        RenderReminderCards();
    }

    private void ReminderBadge_Click(object sender, RoutedEventArgs e)
    {
        if (ReminderPanel.Visibility == Visibility.Visible) ReminderPanel.Visibility = Visibility.Collapsed;
        else OpenReminderCenter();
    }
    private void CloseReminderPanel_Click(object sender, RoutedEventArgs e) => ReminderPanel.Visibility = Visibility.Collapsed;
    private void ClearReadReminders_Click(object sender, RoutedEventArgs e) => ReminderCenterService.ClearRead();

    private void RenderReminderCards()
    {
        ReminderCards.Children.Clear();
        foreach (var reminder in ReminderCenterService.Items)
        {
            var body = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            var title = new TextBlock { Text = reminder.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            var text = new TextBlock { Text = reminder.Description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 6) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            body.Children.Add(title); body.Children.Add(text);
            var buttons = new WrapPanel();
            if (reminder.Action != null)
            {
                var open = new Button { Content = reminder.ActionLabel ?? XCL2.App.Services.Loc.T("Str_Legacy_ba19ba6d585cab4b", "查看"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(9, 4, 9, 4) };
                open.SetResourceReference(StyleProperty, "SecondaryButton");
                open.Click += async (_, _) =>
                {
                    open.IsEnabled = false;
                    ReminderPanel.Visibility = Visibility.Collapsed;
                    try { await ReminderCenterService.ExecuteAsync(reminder.Id); }
                    catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_20d3c639d1538823", "操作未完成：{0}", (ex.Message))); }
                    finally { open.IsEnabled = true; }
                };
                buttons.Children.Add(open);
            }
            if (reminder.SecondaryAction != null)
            {
                var secondary = new Button { Content = reminder.SecondaryLabel ?? XCL2.App.Services.Loc.T("Str_Nav_More", "更多"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(9, 4, 9, 4) };
                secondary.SetResourceReference(StyleProperty, "SecondaryButton");
                secondary.Click += async (_, _) =>
                {
                    secondary.IsEnabled = false;
                    ReminderPanel.Visibility = Visibility.Collapsed;
                    try { await ReminderCenterService.ExecuteAsync(reminder.Id, secondary: true); }
                    catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_20d3c639d1538823", "操作未完成：{0}", (ex.Message))); }
                    finally { secondary.IsEnabled = true; }
                };
                buttons.Children.Add(secondary);
            }
            var dismiss = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_dbc9f09d188a307f", "忽略"), Padding = new Thickness(9, 4, 9, 4) };
            dismiss.SetResourceReference(StyleProperty, "SecondaryButton");
            dismiss.Click += (_, _) => ReminderCenterService.Dismiss(reminder.Key);
            buttons.Children.Add(dismiss); body.Children.Add(buttons); ReminderCards.Children.Add(body);
        }
        if (ReminderCards.Children.Count == 0) ReminderCards.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_f3a82197112caaac", "没有待查看的通知。") });
    }
}
