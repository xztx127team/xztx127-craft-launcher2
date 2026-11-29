using System.Windows;
using XCL2.App.Models;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private void InitializeRecoverySettings(AppConfig cfg)
    {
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
    private void OpenModSnapshots_Click(object sender, RoutedEventArgs e) => _owner.OpenModUpdateSnapshots();
}
