using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private WindowsCompatibilityMode _savedWindowsCompatibilityMode;
    private WindowsCompatibilityTarget _savedWindowsCompatibilityTarget;
    private WindowsCompatibilityTarget _selectedWindowsCompatibilityTarget = WindowsCompatibilityTarget.Windows7;
    private WindowsCompatibilityMode _lastWindowsCompatibilitySelection;
    private Button? _windowsCompatibilityTargetButton;
    private bool _choosingWindowsCompatibilityTarget;

    private void InitializeWindowsCompatibilitySettings(AppConfig config)
    {
        _savedWindowsCompatibilityMode = config.WindowsCompatibilityMode;
        _savedWindowsCompatibilityTarget = config.WindowsCompatibilityTarget;
        _selectedWindowsCompatibilityTarget = WindowsCompatibilityService.NormalizeTarget(config.WindowsCompatibilityTarget);
        if (!WindowsCompatibilityModeCombo.Items.OfType<ComboBoxItem>().Any(item => Equals(item.Tag, "Custom")))
            WindowsCompatibilityModeCombo.Items.Add(new ComboBoxItem { Content = XCL2.App.Services.Loc.T("Str_Legacy_eccc3531e5642e81", "自定义 Windows 版本…"), Tag = "Custom" });
        if (_windowsCompatibilityTargetButton == null && WindowsCompatibilityModeCombo.Parent is StackPanel panel)
        {
            _windowsCompatibilityTargetButton = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 8, 0, 4)
            };
            _windowsCompatibilityTargetButton.Click += (_, _) => ChooseWindowsCompatibilityTarget(SelectedWindowsCompatibilityMode);
            panel.Children.Insert(panel.Children.IndexOf(WindowsCompatibilityModeCombo) + 1, _windowsCompatibilityTargetButton);
        }
        SelectComboByTag(WindowsCompatibilityModeCombo, config.WindowsCompatibilityMode.ToString());
        if (WindowsCompatibilityModeCombo.SelectedItem == null) WindowsCompatibilityModeCombo.SelectedIndex = 0;
        _lastWindowsCompatibilitySelection = SelectedWindowsCompatibilityMode;
        RefreshWindowsCompatibilityStatus();
    }

    private WindowsCompatibilityMode SelectedWindowsCompatibilityMode
        => Enum.TryParse<WindowsCompatibilityMode>(
            (WindowsCompatibilityModeCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var mode)
            ? mode : WindowsCompatibilityMode.Auto;

    private void WindowsCompatibilityModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WindowsCompatibilityStatusText == null) return;
        var previous = _lastWindowsCompatibilitySelection;
        _lastWindowsCompatibilitySelection = SelectedWindowsCompatibilityMode;
        RefreshWindowsCompatibilityStatus();
        if (_suppressDirtyTracking || _choosingWindowsCompatibilityTarget) return;
        if (SelectedWindowsCompatibilityMode == WindowsCompatibilityMode.Custom)
        {
            // Wait until the combo popup closes before stacking the embedded picker.
            Dispatcher.BeginInvoke(new Action(() => ChooseWindowsCompatibilityTarget(previous)), DispatcherPriority.Background);
            return;
        }
        var warning = WindowsCompatibilitySelectionWarning(SelectedWindowsCompatibilityMode);
        if (warning != null) ToastService.Show(warning, ToastService.ToastKind.Warning, 8);
    }

    private void ChooseWindowsCompatibilityTarget(WindowsCompatibilityMode previous)
    {
        if (_choosingWindowsCompatibilityTarget || SelectedWindowsCompatibilityMode != WindowsCompatibilityMode.Custom) return;
        _choosingWindowsCompatibilityTarget = true;
        WindowsCompatibilityModeCombo.IsDropDownOpen = false;
        var oldSuppression = _suppressDirtyTracking;
        _suppressDirtyTracking = true;
        _editDebounceTimer?.Stop();
        try
        {
            var dialog = new WindowsCompatibilityTargetDialog(_selectedWindowsCompatibilityTarget);
            if (dialog.ShowDialog() == true) _selectedWindowsCompatibilityTarget = dialog.SelectedTarget;
            else SelectComboByTag(WindowsCompatibilityModeCombo, previous.ToString());
            _lastWindowsCompatibilitySelection = SelectedWindowsCompatibilityMode;
            RefreshWindowsCompatibilityStatus();
        }
        finally
        {
            _suppressDirtyTracking = oldSuppression;
            _choosingWindowsCompatibilityTarget = false;
        }
        OnSettingsEdited();
    }

    private static string? WindowsCompatibilitySelectionWarning(WindowsCompatibilityMode mode)
    {
        var current = WindowsCompatibilityService.Current;
        if (current.IsLegacyWindows && mode == WindowsCompatibilityMode.Disabled)
            return XCL2.App.Services.Loc.T("Str_Legacy_d7efed3220f16a2e", "关闭兼容模式后可能会导致部分功能不可用。建议在 Windows 8.1 及更早版本保持自动或开启。");
        if (current.IsWindows && current.OsVersion.Major >= 10 && mode == WindowsCompatibilityMode.Enabled)
            return XCL2.App.Services.Loc.T("Str_Legacy_4c97dd98e405cd1a", "在 Windows 10 及以上开启兼容模式后，一些功能运行速度会减慢，效率会降低。");
        return null;
    }

    private void RefreshWindowsCompatibilityStatus()
    {
        if (WindowsCompatibilityStatusText == null) return;
        var current = WindowsCompatibilityService.Current;
        var selected = SelectedWindowsCompatibilityMode;
        var preview = WindowsCompatibilityService.Evaluate(current.OsVersion, selected, current.IsWindows, _selectedWindowsCompatibilityTarget);
        var state = preview.IsEnabled ? preview.DisplayName : "兼容模式关闭";
        var warning = preview.IsUntestedTarget ? WindowsCompatibilityService.UntestedWarning : WindowsCompatibilitySelectionWarning(selected);
        WindowsCompatibilityStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_61fe233377b9dd2e", "当前系统：Windows {0}；保存后：{1}。{2}{3}", (current.OsVersion), (state), ((warning == null ? "" : "\n" + warning)), ((selected == WindowsCompatibilityMode.Custom ? "\n" + WindowsCompatibilityService.RuntimeNotice : "")));
        if (_windowsCompatibilityTargetButton != null)
        {
            _windowsCompatibilityTargetButton.Visibility = selected == WindowsCompatibilityMode.Custom ? Visibility.Visible : Visibility.Collapsed;
            _windowsCompatibilityTargetButton.Content = XCL2.App.Services.Loc.F("Str_Legacy_4a04f567d33d6786", "选择版本：{0}", (WindowsCompatibilityService.TargetName(_selectedWindowsCompatibilityTarget)));
        }
    }

    private void SaveWindowsCompatibilitySettings(AppConfig config)
    {
        config.WindowsCompatibilityMode = SelectedWindowsCompatibilityMode;
        config.WindowsCompatibilityTarget = _selectedWindowsCompatibilityTarget;
    }

    private void ApplyWindowsCompatibilitySettings(AppConfig config)
    {
        WindowsCompatibilityService.Configure(config.WindowsCompatibilityMode, config.WindowsCompatibilityTarget);
        LegacyWindowsUiCompatibility.ApplyCurrentSettings();
        SurfaceAppearance.NotifyChanged();
        if (_savedWindowsCompatibilityMode != config.WindowsCompatibilityMode || _savedWindowsCompatibilityTarget != config.WindowsCompatibilityTarget)
        {
            _savedWindowsCompatibilityMode = config.WindowsCompatibilityMode;
            _savedWindowsCompatibilityTarget = config.WindowsCompatibilityTarget;
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_ad130c3dde642e6a", "兼容模式设置已保存，后续操作使用新设置；重启可让已存在的窗口和连接重新应用。"));
        }
        RefreshWindowsCompatibilityStatus();
    }
}
