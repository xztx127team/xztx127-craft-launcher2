using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;
using XCL2.App.Views.Tools;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private async void ManagePinnedWindows_Click(object sender, RoutedEventArgs e)
        => await OverlayDialogService.ShowModalAsync(new PinSettingsDialog(_owner));
}

internal sealed class PinSettingsDialog : OverlayDialogControl
{
    private readonly ComboBox _rules = new() { MinWidth = 120, MaxWidth = 460, Margin = new Thickness(0, 3, 8, 3) };
    private readonly Button _forget = new() { Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 3, 0, 3) };
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap };

    internal PinSettingsDialog(MainWindow owner)
    {
        OverlayViewportSizing.Observe(this, owner, available =>
        {
            Width = Math.Min(700, available.Width);
            Height = Math.Min(660, available.Height);
        });
        var panel = new DockPanel { Margin = new Thickness(12) };
        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);
        _notice.SetResourceReference(TextBlock.TextProperty, "Str_Pin_Hint");
        footer.Children.Add(_notice);
        var deviceRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 3) };
        var preview = new TextBox { IsReadOnly = true, MinWidth = 240, Visibility = Visibility.Collapsed,
            VerticalContentAlignment = VerticalAlignment.Center };
        var showId = new Button { Content = "预览设备识别码", Padding = new Thickness(8, 4, 8, 4) };
        var copyId = new Button { Content = "复制设备识别码", Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(6, 0, 6, 0) };
        showId.Click += (_, _) =>
        {
            try
            {
                bool show = preview.Visibility != Visibility.Visible;
                preview.Text = show ? TokenGateService.DeviceId : "";
                preview.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                showId.Content = show ? "收起识别码" : "预览设备识别码";
            }
            catch (Exception ex) { _notice.Text = ex.Message; }
        };
        copyId.Click += (_, _) =>
        {
            try { Clipboard.SetText(TokenGateService.DeviceId); _notice.Text = "已复制 XCL 设备识别码。"; }
            catch (Exception ex) { _notice.Text = ex.Message; }
        };
        deviceRow.Children.Add(showId); deviceRow.Children.Add(copyId); deviceRow.Children.Add(preview);
        footer.Children.Add(deviceRow);
        var commands = new WrapPanel();
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        label.SetResourceReference(TextBlock.TextProperty, "Str_Pin_Saved");
        commands.Children.Add(label);
        commands.Children.Add(_rules);
        _forget.SetResourceReference(ContentControl.ContentProperty, "Str_Pin_Forget");
        commands.Children.Add(_forget);
        var close = new Button { Margin = new Thickness(8, 3, 0, 3), Padding = new Thickness(10, 4, 10, 4) };
        close.SetResourceReference(ContentControl.ContentProperty, "Str_Common_Close");
        close.Click += (_, _) => Close();
        commands.Children.Add(close);
        footer.Children.Add(commands);
        _forget.Click += async (_, _) =>
        {
            if (_rules.SelectedItem is not SavedWindowPin rule) return;
            try { await WindowPinService.ForgetAsync(rule); RefreshRules(); }
            catch (Exception ex) { _notice.Text = ex.Message; }
        };
        _rules.SelectionChanged += (_, _) => _forget.IsEnabled = _rules.SelectedItem != null;
        panel.Children.Add(new WindowPinTool(owner.ConfigService, persistent: true));
        Content = panel;
        Loaded += (_, _) => { WindowPinService.RulesChanged -= RefreshRules; WindowPinService.RulesChanged += RefreshRules; RefreshRules(); };
        Unloaded += (_, _) => WindowPinService.RulesChanged -= RefreshRules;
    }

    private void RefreshRules()
    {
        var selected = _rules.SelectedItem;
        _rules.ItemsSource = WindowPinService.SavedRules.ToArray();
        _rules.SelectedItem = selected;
        if (_rules.SelectedIndex < 0 && _rules.Items.Count > 0) _rules.SelectedIndex = 0;
        _forget.IsEnabled = _rules.SelectedItem != null;
        _notice.SetResourceReference(TextBlock.TextProperty, WindowPinService.ShortcutUnavailable ? "Str_Pin_F3Busy" : "Str_Pin_Hint");
    }
}
