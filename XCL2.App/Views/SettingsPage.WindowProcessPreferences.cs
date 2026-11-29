using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private void InitializeWindowProcessPreferences(AppConfig config)
    {
        InitializeTitleBarSettings(config);
        LauncherWindowTitleBox.Text = config.LauncherWindowTitle;
        GameWindowTitleBox.Text = config.GameWindowTitle;
        SelectComboByTag(GameProcessPriorityCombo, config.GameProcessPriority);
        if (GameProcessPriorityCombo.SelectedIndex < 0) GameProcessPriorityCombo.SelectedIndex = 0;
    }

    private void SaveWindowProcessPreferences(AppConfig config)
    {
        SaveTitleBarSettings(config);
        // AppConfig setters normalize imported as well as interactively edited values.
        config.LauncherWindowTitle = LauncherWindowTitleBox.Text;
        config.GameWindowTitle = GameWindowTitleBox.Text;
        config.GameProcessPriority = (GameProcessPriorityCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Normal";
        RunWithoutDirtyTracking(() =>
        {
            LauncherWindowTitleBox.Text = config.LauncherWindowTitle;
            GameWindowTitleBox.Text = config.GameWindowTitle;
            SelectComboByTag(GameProcessPriorityCombo, config.GameProcessPriority);
        });
    }

    private static void ResetWindowProcessPreferences(AppConfig config)
    {
        config.TitleBarBackground = TitleBarBackgroundMode.Theme;
        config.TitleBarOpacityPercent = 65;
        config.TitleBarColor = "#243247";
        config.TitleBarImagePath = "";
        config.TitleBarImageFocus = TitleBarImageFocus.Center;
        config.TitleBarImageTintPercent = 0;
        config.TitleBarShowIcon = true;
        config.TitleBarCenterTitle = false;
        config.TitleBarCompactTools = false;
        config.LauncherWindowTitle = "";
        config.GameWindowTitle = "";
        config.GameProcessPriority = "Normal";
    }

    private void ResetWindowProcessPreferences_Click(object sender, RoutedEventArgs e)
    {
        // Reset the draft only; the existing manual/automatic save and undo flows apply.
        RunWithoutDirtyTracking(() =>
        {
            LauncherWindowTitleBox.Text = "";
            GameWindowTitleBox.Text = "";
            GameProcessPriorityCombo.SelectedIndex = 0;
        });
        OnSettingsEdited();
    }
}
