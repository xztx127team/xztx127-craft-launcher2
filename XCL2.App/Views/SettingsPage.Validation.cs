using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private readonly Dictionary<FrameworkElement, TextBlock> _validationHints = new();
    private readonly Dictionary<FrameworkElement, string> _validationErrors = new();
    private string _lastValidationNotice = "";
    private bool _settingsWriteCommitted;

    private void SetSettingError(FrameworkElement input, string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            _validationErrors.Remove(input);
            if (_validationHints.TryGetValue(input, out var existing)) existing.Visibility = Visibility.Collapsed;
            AutomationProperties.SetHelpText(input, "");
            return;
        }
        _validationErrors[input] = message;
        AutomationProperties.SetHelpText(input, message);
        if (!_validationHints.TryGetValue(input, out var hint))
        {
            hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 4, 0, 4), MaxWidth = 520 };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            if (input.Parent is Panel parent)
            {
                // The hint is real layout content, not an adorner that disappears on scroll/template rebuild.
                var index = parent.Children.IndexOf(input);
                var host = new StackPanel { Margin = input.Margin, HorizontalAlignment = input.HorizontalAlignment,
                    VerticalAlignment = input.VerticalAlignment };
                Grid.SetRow(host, Grid.GetRow(input)); Grid.SetColumn(host, Grid.GetColumn(input));
                Grid.SetRowSpan(host, Grid.GetRowSpan(input)); Grid.SetColumnSpan(host, Grid.GetColumnSpan(input));
                DockPanel.SetDock(host, DockPanel.GetDock(input));
                if (parent is StackPanel { Orientation: Orientation.Horizontal } || parent is WrapPanel)
                    host.MaxWidth = double.IsNaN(input.Width) ? Math.Max(160, input.ActualWidth) : Math.Max(120, input.Width);
                parent.Children.RemoveAt(index);
                input.Margin = new Thickness(0);
                host.Children.Add(input); host.Children.Add(hint); parent.Children.Insert(index, host);
            }
            else if (input.Parent is Decorator decorator && ReferenceEquals(decorator.Child, input))
            {
                decorator.Child = null;
                var host = new StackPanel(); host.Children.Add(input); host.Children.Add(hint); decorator.Child = host;
            }
            else if (input.Parent is ContentControl content && ReferenceEquals(content.Content, input))
            {
                content.Content = null;
                var host = new StackPanel(); host.Children.Add(input); host.Children.Add(hint); content.Content = host;
            }
            else
            {
                // Unusual templated hosts still get persistent red text beside the nearest settings frame.
                DependencyObject? ancestor = LogicalTreeHelper.GetParent(input);
                while (ancestor != null && ancestor is not Panel and not SettingsRows) ancestor = LogicalTreeHelper.GetParent(ancestor);
                if (ancestor is Panel host) host.Children.Add(hint);
                else if (ResolveTopLevelRow(input) is { } row) SettingsRootPanel.Items.Insert(SettingsRootPanel.Items.IndexOf(row) + 1, hint);
                else SettingsRootPanel.Items.Add(hint);
            }
            _validationHints[input] = hint;
        }
        hint.Text = XCL2.App.Services.Loc.F("Str_Legacy_7663588ce92af95e", "{0} 当前内容尚未保存。", (message));
        hint.Visibility = Visibility.Visible;
    }

    private void LocateSettingError()
    {
        var target = _validationErrors.Keys.FirstOrDefault();
        if (target == null) return;
        // A user-hidden row can still contain an invalid active setting. Temporarily reveal
        // only through the existing F10 policy so “定位问题” always leads to an editable field.
        bool hiddenByPreference = false;
        for (DependencyObject? node = target; node != null; node = LogicalTreeHelper.GetParent(node))
            if (node is FrameworkElement element && _settingsHiddenElements.Contains(element)) hiddenByPreference = true;
        if (hiddenByPreference)
        {
            SettingsVisibilityService.TemporaryRevealActive = true;
            ApplySettingsItemVisibility();
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_35796b1732f1eb4c", "已临时显示包含问题的隐藏设置；修正后可按 F10 恢复隐藏。"));
        }
        // Expand ancestors only. No value assignment, normalization, or validation runs during navigation.
        for (DependencyObject? node = target; node != null; node = LogicalTreeHelper.GetParent(node))
            if (node is Expander expander) expander.IsExpanded = true;
        RealizeSettingsRow(target);
        Dispatcher.BeginInvoke(new Action(() => { target.BringIntoView(); target.Focus(); }), DispatcherPriority.Loaded);
    }

    private void NotifySettingErrors(bool focusFirst)
    {
        _hasUnsavedChanges = true;
        var message = XCL2.App.Services.Loc.F("Str_Legacy_b1957e24eade7409", "有 {0} 项设置需要修正，尚未保存。", (_validationErrors.Count));
        StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_fbcef6a11b4b76f2", "{0} 请查看输入框下方红字，或点击“定位问题”。", (message));
        var signature = string.Join("\n", _validationErrors.Select(pair => pair.Key.Name + ":" + pair.Value));
        if (focusFirst || signature != _lastValidationNotice)
        {
            ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_7beea554a3aa357e", "{0} 输入内容已保留，请按红字提示修改。", (message)));
            ToastService.ShowActionPrompt(message, XCL2.App.Services.Loc.T("Str_Legacy_de060a16b6582b56", "定位问题"), LocateSettingError,
                hint: XCL2.App.Services.Loc.T("Str_Legacy_e2e53a46b010df3a", "输入内容会保留，不会在滚动或失去焦点时自动修改。"), key: "settings-validation", dismissible: true);
            _lastValidationNotice = signature;
        }
        if (focusFirst) LocateSettingError();
    }

    private bool IsPreciseSettingActive(Slider slider, TextBox editor)
    {
        if (!PreciseSliderInputsEnabled || !slider.IsEnabled || !editor.IsEnabled) return false;
        for (DependencyObject? node = editor; node != null; node = LogicalTreeHelper.GetParent(node))
            if (node is UIElement element && element.Visibility != Visibility.Visible) return false;
        // A closed Expander has visible logical content and must retain validation of an edited value.
        return true;
    }

    private bool ValidateSettingsDraft(bool focusFirst = false)
    {
        var hadErrors = _validationErrors.Count > 0;
        foreach (var input in _validationErrors.Keys.ToArray()) SetSettingError(input, null);
        ValidateExperienceSettings();
        ValidateAdditionalSettings();
        ValidateNetworkProxySettings();
        foreach (var (slider, editor) in _preciseSliderEditors)
        {
            if (!IsPreciseSettingActive(slider, editor)) continue;
            if (!SettingsInputValidation.TryNumber(editor.Text, slider.Minimum, slider.Maximum, false, out _))
                SetSettingError(editor, XCL2.App.Services.Loc.F("Str_Legacy_7efa61a68bb69bdc", "请输入 {0}–{1} 之间的有效数值。", (slider.Minimum), (slider.Maximum)));
        }
        if (_validationErrors.Count != 0) { NotifySettingErrors(focusFirst); return false; }
        _lastValidationNotice = "";
        if (hadErrors) StatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_0e97f3808580bb43", "设置问题已修正，等待保存。");
        ToastService.DismissActionPrompt("settings-validation");
        return true;
    }

    private void ValidateAdditionalSettings()
    {
        if (TitleBarColorBox.IsEnabled && (TitleBarColorBox.Text.Length != 7
            || TitleBarColorBox.Text[0] != '#' || !TitleBarColorBox.Text.Skip(1).All(Uri.IsHexDigit)))
            SetSettingError(TitleBarColorBox, Loc.T("Str_TitleBar_InvalidColor", "请输入 #RRGGBB 格式的颜色，例如 #243247。"));
        if (SelectedTitleBarMode == TitleBarBackgroundMode.Image && !System.IO.File.Exists(TitleBarImagePathBox.Text))
            SetSettingError(TitleBarImagePathBox, Loc.T("Str_TitleBar_InvalidImage", "请选择存在的本地图片文件。"));
        void Number(TextBox box, string label, double min, double max, bool integer = true, bool active = true)
        {
            if (active && !SettingsInputValidation.TryNumber(box.Text, min, max, integer, out _))
                SetSettingError(box, XCL2.App.Services.Loc.F("Str_Legacy_e332098ed49c3b89", "{0}需为 {1}–{2} 之间的{3}。", (label), (min), (max), ((integer ? "整数" : "数值"))));
        }
        Number(WidthBox, XCL2.App.Services.Loc.T("Str_Legacy_8722cb5d95377b9c", "游戏窗口宽度"), 1, int.MaxValue);
        Number(HeightBox, XCL2.App.Services.Loc.T("Str_Legacy_49daec8247cab5d1", "游戏窗口高度"), 1, int.MaxValue);
        Number(ThreadCountBox, XCL2.App.Services.Loc.T("Str_Legacy_1f41de4bed9289bb", "下载线程数"), 1, 64, active: MultiThreadDownloadCheck.IsChecked == true);
        Number(SpeedLimitBox, XCL2.App.Services.Loc.T("Str_Legacy_4433f703f6732628", "下载速度限制"), 0, int.MaxValue);
        Number(DownloadListBatchSizeBox, XCL2.App.Services.Loc.T("Str_Legacy_308a7d03881461dd", "每次加载条数"), 10, 100);
        Number(AccountTokenGraceDaysBox, XCL2.App.Services.Loc.T("Str_Legacy_b9f519a26f708bca", "账号宽限天数"), 0, int.MaxValue);
        Number(FeatureSearchOffsetXBox, XCL2.App.Services.Loc.T("Str_Legacy_313f9c0dad9daaec", "搜索框水平偏移"), -10000, 10000, false, ShowFeatureSearchCheck.IsChecked == true);
        Number(FeatureSearchOffsetYBox, XCL2.App.Services.Loc.T("Str_Legacy_2757427bbd05fa03", "搜索框垂直偏移"), -10000, 10000, false, ShowFeatureSearchCheck.IsChecked == true);
        Number(ScheduledBackupIntervalBox, XCL2.App.Services.Loc.T("Str_Legacy_a78959f73b6514fb", "备份间隔（小时）"), 1, 720, active: ScheduledBackupCheck.IsChecked == true);
        Number(ScheduledBackupRetentionBox, XCL2.App.Services.Loc.T("Str_Legacy_4054d6c2512d299c", "备份保留数"), 1, 100, active: ScheduledBackupCheck.IsChecked == true);
        Number(TouchScaleBox, XCL2.App.Services.Loc.T("Str_Legacy_466d4137b6494a0b", "触控按钮缩放"), 0.5, 2, false, TouchModeCheck.IsChecked == true);
        Number(TouchOpacityBox, XCL2.App.Services.Loc.T("Str_Legacy_84be3ff9276e0563", "触控按钮不透明度"), 20, 100, false, TouchModeCheck.IsChecked == true);
        Number(TouchSensitivityBox, XCL2.App.Services.Loc.T("Str_Legacy_520a2cc7a94665bd", "触控灵敏度"), 0.4, 4, false, TouchModeCheck.IsChecked == true);
        var rotation = ParseRotationMode(BackgroundRotationModeCombo);
        if (BackgroundRotationModeCombo.IsEnabled && rotation == AppearanceRotationMode.CustomInterval)
            Number(BackgroundRotationIntervalBox, XCL2.App.Services.Loc.T("Str_Legacy_2bdce3ec1330ae01", "背景轮换间隔（分钟）"), 1, int.MaxValue);
        if (BackgroundRotationModeCombo.IsEnabled && rotation == AppearanceRotationMode.FixedTime
            && !SettingsInputValidation.TryClock(BackgroundRotationFixedTimeBox.Text, out _))
            SetSettingError(BackgroundRotationFixedTimeBox, XCL2.App.Services.Loc.T("Str_Legacy_6e2e3772fc985efe", "请输入 24 小时时刻，例如 08:30 或 23:59。"));
        if (_accentInputPending && (UiSkinCombo.SelectedItem as ComboBoxItem)?.Tag as string == ThemeService.SkinCustom
            && NormalizeAccentColor(CustomAccentColorBox.Text) == null)
            SetSettingError(CustomAccentColorBox, XCL2.App.Services.Loc.T("Str_Legacy_df08d15512f5a1b3", "请输入有效颜色，例如 #4C9AFF。"));
    }

    private void CommitValidatedPreciseSliders()
    {
        foreach (var (slider, editor) in _preciseSliderEditors)
        {
            if (!IsPreciseSettingActive(slider, editor) || !SettingsInputValidation.TryNumber(editor.Text, slider.Minimum, slider.Maximum, false, out var value)) continue;
            if (slider.IsSnapToTickEnabled && slider.TickFrequency > 0)
                value = slider.Minimum + Math.Round((value - slider.Minimum) / slider.TickFrequency) * slider.TickFrequency;
            slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
            editor.Text = slider.Value.ToString("0.###", CultureInfo.CurrentCulture);
        }
    }
}
