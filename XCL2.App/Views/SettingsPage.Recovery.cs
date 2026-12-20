using System.Windows;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private NotificationButtonLayout _pendingNotificationLayout = new(false, 1, 1, 118, 38);
    private NotificationButtonLayout _initialNotificationLayout = new(false, 1, 1, 118, 38);
    private void InitializeRecoverySettings(AppConfig cfg)
    {
        _pendingNotificationLayout = NotificationButtonLayout.FromConfig(cfg);
        _initialNotificationLayout = _pendingNotificationLayout;
        BubbleCorner.ItemsSource = BadgeCorner.ItemsSource = new[] { "左上", "右上", "左下", "右下" };
        BubbleCorner.SelectedIndex = Math.Clamp(cfg.NotificationBubbleCorner, 0, 3);
        BadgeCorner.SelectedIndex = Math.Clamp(cfg.NotificationButtonCorner, 0, 3);
        BadgeScale.Value = cfg.NotificationButtonScale;
        BadgeInset.Value = cfg.NotificationButtonInset;
        ReminderBadgeCheck.IsChecked = cfg.ShowReminderBadge;
        LaunchHealthCheck.IsChecked = cfg.EnableLaunchHealthCheck;
        SelectComboByTag(LaunchHealthModeCombo, cfg.IntegrityCheckMode == IntegrityCheckMode.Strict ? "Strict" : "Simple");
        SelectComboByTag(LaunchCheckNetworkCombo, cfg.LaunchCheckNetworkMode.ToString());
        ExpandedCheckAfterCrashCheck.IsChecked = cfg.OfferExpandedCheckAfterCrash;
        RememberDownloadsCheck.IsChecked = cfg.RememberInterruptedDownloads;
        ModSnapshotCheck.IsChecked = cfg.SnapshotBeforeModUpdates;
        ModSnapshotCountSlider.Value = Math.Clamp(cfg.ModUpdateSnapshotRetentionCount, 1, 100);
        ModSnapshotSpaceSlider.Value = Math.Clamp(cfg.ModUpdateSnapshotMaxMb, 64, 16384);
    }
    private void SaveRecoverySettings(AppConfig cfg)
    {
        // Direct dragging can update the live button while this settings page is open.
        // Preserve that newer value unless the layout editor itself has a pending edit.
        if (_pendingNotificationLayout != _initialNotificationLayout) _pendingNotificationLayout.Apply(cfg);
        _initialNotificationLayout = _pendingNotificationLayout = NotificationButtonLayout.FromConfig(cfg);
        cfg.NotificationBubbleCorner = BubbleCorner.SelectedIndex;
        cfg.NotificationButtonCorner = BadgeCorner.SelectedIndex;
        cfg.NotificationButtonScale = (int)BadgeScale.Value;
        cfg.NotificationButtonInset = (int)BadgeInset.Value;
        cfg.ShowReminderBadge = ReminderBadgeCheck.IsChecked == true;
        cfg.EnableLaunchHealthCheck = LaunchHealthCheck.IsChecked == true;
        cfg.IntegrityCheckMode = TagOf(LaunchHealthModeCombo) == "Strict" ? IntegrityCheckMode.Strict : IntegrityCheckMode.Simple;
        cfg.LaunchCheckNetworkMode = Enum.TryParse<LaunchCheckNetworkMode>(TagOf(LaunchCheckNetworkCombo), out var networkMode)
            ? networkMode : LaunchCheckNetworkMode.Automatic;
        cfg.OfferExpandedCheckAfterCrash = ExpandedCheckAfterCrashCheck.IsChecked == true;
        cfg.RememberInterruptedDownloads = RememberDownloadsCheck.IsChecked == true;
        cfg.SnapshotBeforeModUpdates = ModSnapshotCheck.IsChecked == true;
        cfg.ModUpdateSnapshotRetentionCount = (int)Math.Clamp(ModSnapshotCountSlider.Value, 1, 100);
        cfg.ModUpdateSnapshotMaxMb = (int)Math.Clamp(ModSnapshotSpaceSlider.Value, 64, 16384);
    }
    private void EditDialogRoutes(object sender, RoutedEventArgs e)
    {
        var editor = new DialogDeliveryEditor(_owner.ConfigService.Config);
        if (OverlayDialogService.ShowModal(editor, forceVisible: true) == true)
        {
            _owner.ConfigService.Config.DialogDeliveryRules = editor.Rules;
            _owner.ConfigService.Save();
        }
    }

    private void OpenReminders_Click(object sender, RoutedEventArgs e) => _owner.OpenReminderCenter();
    private void EditNotificationButtonLayout_Click(object sender, RoutedEventArgs e)
    {
        var initial = _pendingNotificationLayout;
        if (!initial.Custom)
            initial = initial with { X = BadgeCorner.SelectedIndex is 0 or 2 ? 0 : 1,
                Y = BadgeCorner.SelectedIndex is 0 or 1 ? 0 : 1,
                Width = 118 * BadgeScale.Value / 100, Height = 38 * BadgeScale.Value / 100 };
        var editor = new NotificationButtonLayoutEditor(initial);
        if (OverlayDialogService.ShowModal(editor, forceVisible: true) != true) return;
        _initialNotificationLayout = NotificationButtonLayout.FromConfig(_owner.ConfigService.Config);
        _pendingNotificationLayout = editor.Layout;
        OnSettingsEdited();
    }
    private void ResetNotificationButtonLayout_Click(object sender, RoutedEventArgs e)
    {
        _initialNotificationLayout = NotificationButtonLayout.FromConfig(_owner.ConfigService.Config);
        _pendingNotificationLayout = new(false, 1, 1, 118, 38);
        OnSettingsEdited();
    }
    private void OpenModSnapshots_Click(object sender, RoutedEventArgs e) => _owner.OpenModUpdateSnapshots();
}
