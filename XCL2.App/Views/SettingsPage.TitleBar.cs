using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private void InitializeTitleBarSettings(AppConfig config)
    {
        SelectComboByTag(TitleBarBackgroundCombo, config.TitleBarBackground.ToString());
        TitleBarOpacitySlider.Value = config.TitleBarOpacityPercent;
        TitleBarColorBox.Text = config.TitleBarColor;
        TitleBarImagePathBox.Text = config.TitleBarImagePath;
        SelectComboByTag(TitleBarFocusCombo, config.TitleBarImageFocus.ToString());
        TitleBarTintSlider.Value = config.TitleBarImageTintPercent;
        TitleBarCenterCheck.IsChecked = config.TitleBarCenterTitle;
        TitleBarIconCheck.IsChecked = config.TitleBarShowIcon;
        TitleBarCompactToolsCheck.IsChecked = config.TitleBarCompactTools;
        UpdateTitleBarPreview();
        Unloaded -= TitleBarSettings_Unloaded;
        Unloaded += TitleBarSettings_Unloaded;
    }

    private void TitleBarSettings_Unloaded(object sender, RoutedEventArgs e) => _owner.EndTitleBarPreview();

    private TitleBarBackgroundMode SelectedTitleBarMode =>
        Enum.TryParse<TitleBarBackgroundMode>((TitleBarBackgroundCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var mode)
            ? mode : TitleBarBackgroundMode.Theme;

    private void SaveTitleBarSettings(AppConfig config)
    {
        config.TitleBarBackground = SelectedTitleBarMode;
        config.TitleBarOpacityPercent = (int)TitleBarOpacitySlider.Value;
        config.TitleBarColor = NormalizeAccentColor(TitleBarColorBox.Text) ?? config.TitleBarColor;
        config.TitleBarImagePath = TitleBarImagePathBox.Text;
        config.TitleBarImageFocus = SelectedImageFocus;
        config.TitleBarImageTintPercent = (int)TitleBarTintSlider.Value;
        config.TitleBarCenterTitle = TitleBarCenterCheck.IsChecked == true;
        config.TitleBarShowIcon = TitleBarIconCheck.IsChecked == true;
        config.TitleBarCompactTools = TitleBarCompactToolsCheck.IsChecked == true;
        RunWithoutDirtyTracking(() => TitleBarColorBox.Text = config.TitleBarColor);
        _owner.EndTitleBarPreview();
    }

    private void TitleBarAppearance_Changed(object sender, SelectionChangedEventArgs e) => UpdateTitleBarPreview();
    private void TitleBarOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateTitleBarPreview();
    private void TitleBarColor_Changed(object sender, TextChangedEventArgs e)
    {
        if (TitleBarSpectrum != null && NormalizeAccentColor(TitleBarColorBox.Text) is string hex)
            TitleBarSpectrum.SelectedColor = (Color)ColorConverter.ConvertFromString(hex)!;
        UpdateTitleBarPreview();
    }

    private void TitleBarSpectrum_Committed(object? sender, EventArgs e)
    {
        if (TitleBarColorBox?.IsEnabled != true) return;
        var color = TitleBarSpectrum.SelectedColor;
        TitleBarColorBox.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }
    private void TitleBarDetail_Changed(object sender, RoutedEventArgs e) => UpdateTitleBarPreview();

    private TitleBarImageFocus SelectedImageFocus =>
        Enum.TryParse<TitleBarImageFocus>((TitleBarFocusCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var focus)
            ? focus : TitleBarImageFocus.Center;

    private void UpdateTitleBarPreview()
    {
        if (TitleBarImageDetails == null || TitleBarCompactToolsCheck == null) return;
        var mode = SelectedTitleBarMode;
        TitleBarOpacitySlider.IsEnabled = mode is TitleBarBackgroundMode.Desktop or TitleBarBackgroundMode.Launcher;
        TitleBarColorBox.IsEnabled = mode is TitleBarBackgroundMode.Solid or TitleBarBackgroundMode.Launcher;
        TitleBarColorEditor.Visibility = TitleBarColorBox.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        TitleBarImageDetails.Visibility = mode == TitleBarBackgroundMode.Image ? Visibility.Visible : Visibility.Collapsed;
        if (_suppressDirtyTracking) return;
        _owner.PreviewTitleBarAppearance(new TitleBarAppearance(mode, (int)TitleBarOpacitySlider.Value,
            NormalizeAccentColor(TitleBarColorBox.Text) ?? _owner.ConfigService.Config.TitleBarColor,
            TitleBarImagePathBox.Text, SelectedImageFocus, (int)TitleBarTintSlider.Value,
            TitleBarCenterCheck.IsChecked == true, TitleBarIconCheck.IsChecked == true,
            TitleBarCompactToolsCheck.IsChecked == true));
    }

    private void TitleBarImage_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Filter = Loc.T("Str_TitleBar_Image", "自定义图片") + "|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
            CheckFileExists = true
        };
        if (picker.ShowDialog(_owner) != true) return;
        TitleBarImagePathBox.Text = picker.FileName;
        SelectComboByTag(TitleBarBackgroundCombo, "Image");
        UpdateTitleBarPreview();
        OnSettingsEdited();
    }
}
