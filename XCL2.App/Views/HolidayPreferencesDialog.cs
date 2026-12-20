using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private async void HolidaySettings_Click(object sender, RoutedEventArgs e) => await _owner.OpenHolidaySettingsAsync();
}

internal sealed class HolidayPreferencesDialog : OverlayDialogControl
{
    internal LauncherHoliday? Trial { get; private set; }

    internal HolidayPreferencesDialog(MainWindow owner)
    {
        OverlayViewportSizing.Observe(this, owner, available =>
        {
            Width = Math.Min(420, available.Width);
            MaxHeight = Math.Min(560, available.Height);
        });
        var body = new DockPanel { Margin = new Thickness(12) };
        Content = body;
        var title = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,0,0,12) };
        title.SetResourceReference(TextBlock.TextProperty, "Str_Festive_Settings");
        DockPanel.SetDock(title, Dock.Top);
        body.Children.Add(title);

        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,8,0,0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        var cancel = new Button { Padding = new Thickness(12,4,12,4) };
        cancel.SetResourceReference(ContentControl.ContentProperty, "Str_Common_Cancel");
        cancel.Click += (_, _) => Close();
        var save = new Button { Padding = cancel.Padding, Margin = new Thickness(8,0,0,0) };
        save.SetResourceReference(ContentControl.ContentProperty, "Str_Festive_Save");
        footer.Children.Add(cancel);
        footer.Children.Add(save);

        var choices = new StackPanel();
        body.Children.Add(new ScrollViewer { Content = choices, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var config = owner.ConfigService.Config;
        var all = new CheckBox { IsChecked = config.ShowAllRegionalHolidays, Margin = new Thickness(0,0,0,10) };
        all.SetResourceReference(ContentControl.ContentProperty, "Str_Festive_AllLanguages");
        choices.Children.Add(all);
        var boxes = new Dictionary<string, CheckBox>();
        var batch = new WrapPanel { Margin = new Thickness(0,0,0,8) };
        foreach (bool show in new[] { true, false })
        {
            var action = new Button { Content = show ? "全部显示" : "全部隐藏", Padding = new Thickness(10,5,10,5), Margin = new Thickness(0,0,8,0) };
            action.Click += (_,_) => { foreach (var box in boxes.Values) box.IsChecked = show; };
            batch.Children.Add(action);
        }
        choices.Children.Add(batch);
        foreach (var entry in HolidayCalendar.Entries)
        {
            var box = new CheckBox { Content = entry.Name, IsChecked = config.HiddenHolidayIds?.Contains(entry.Id) != true, Margin = new Thickness(0,2,0,2) };
            var row = new DockPanel { Margin = new Thickness(0,2,0,2) };
            var icon = new HolidayIllustration { Width = 67, Height = 31 };
            icon.Show(entry.Id, 3, false);
            var preview = new Button { Content = icon, Padding = new Thickness(0), Margin = new Thickness(0,0,10,0), ToolTip = "试玩 · " + entry.Name };
            preview.Click += (_,_) => { Trial = entry; Close(); };
            DockPanel.SetDock(preview, Dock.Left); row.Children.Add(preview);
            var play = new Button { Content = HolidayRound.T("试玩","Play"), Padding = new Thickness(10,2,10,2) };
            System.Windows.Automation.AutomationProperties.SetName(play, entry.Name + " · " + play.Content);
            play.Click += (_,_) => { Trial = entry; Close(); };
            DockPanel.SetDock(play,Dock.Right);
            row.Children.Add(play); row.Children.Add(box); choices.Children.Add(row);
            boxes.Add(entry.Id, box);
        }
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        error.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        choices.Children.Add(error);
        save.Click += (_, _) =>
        {
            var current = owner.ConfigService.Config;
            var previous = current.HiddenHolidayIds;
            var previousAll = current.ShowAllRegionalHolidays;
            current.HiddenHolidayIds = (previous ?? new()).Where(id => !boxes.ContainsKey(id))
                .Concat(boxes.Where(pair => pair.Value.IsChecked != true).Select(pair => pair.Key)).ToList();
            current.ShowAllRegionalHolidays = all.IsChecked == true;
            try { owner.ConfigService.Save(); }
            catch (Exception ex)
            {
                current.HiddenHolidayIds = previous ?? new();
                current.ShowAllRegionalHolidays = previousAll;
                error.Text = Loc.T("Str_Cs_Save_Failed", "保存失败") + " · " + ex.Message;
                return;
            }
            CloseWith(true);
        };
    }
}
