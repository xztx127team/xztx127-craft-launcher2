using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;

namespace XCL2.App.Views;

internal sealed class DialogDeliveryEditor : OverlayDialogControl
{
    internal Dictionary<string, DialogDelivery> Rules { get; }
    private sealed record Choice(string Key, string Label);
    internal DialogDeliveryEditor(AppConfig config)
    {
        Rules = new(config.DialogDeliveryRules ?? new());
        var names = new Dictionary<string, string>();
        foreach (var type in typeof(OverlayDialogControl).Assembly.DefinedTypes.Where(type =>
            !type.IsAbstract && typeof(IOverlayDialog).IsAssignableFrom(type) &&
            !typeof(IRequiredOverlayDialog).IsAssignableFrom(type) && type != typeof(DialogDeliveryEditor) &&
            type != typeof(MessageBoxDialog) && type != typeof(OverlayDialogControl)))
            names["dialog:" + type.Name] = type.Name;
        foreach (var kind in new[] { "提示", "成功", "警告", "错误", "询问" }) names["消息 · " + kind] = "消息 · " + kind;
        foreach (var key in Rules.Keys) names.TryAdd(key, key);
        foreach (var entry in OverlayDialogService.SeenDeliveryTypes)
            names[entry.Key] = entry.Key.StartsWith("消息 · ") ? entry.Key : entry.Value;
        var choices = names.Select(p => new Choice(p.Key, p.Value)).OrderBy(p => p.Label).ToArray();
        var panel = new DockPanel { Margin = new Thickness(18), MaxWidth = 540, MinWidth = 280 };
        var heading = new TextBlock { Text = "弹窗显示方式", FontSize = 19, FontWeight = FontWeights.SemiBold };
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading);
        var search = new TextBox { Margin = new Thickness(0, 12, 0, 8), ToolTip = "按弹窗名称搜索" };
        System.Windows.Automation.AutomationProperties.SetName(search, "搜索弹窗");
        DockPanel.SetDock(search, Dock.Top); panel.Children.Add(search);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        foreach (bool save in new[] { false, true })
        {
            var button = new Button { Content = save ? "保存" : "取消", Margin = new Thickness(8, 0, 0, 0) };
            button.Click += (_, _) => CloseWith(save); actions.Children.Add(button);
        }
        DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions);
        var mode = new ComboBox { ItemsSource = new[] { "使用默认方式", "弹窗", "气泡后收入通知栏", "直接收入通知栏" }, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(mode, Dock.Bottom); panel.Children.Add(mode);
        var list = new ListBox { DisplayMemberPath = nameof(Choice.Label), MaxHeight = 285, MinHeight = 96 };
        bool selecting = false;
        list.SelectionChanged += (_, _) =>
        {
            selecting = true;
            mode.IsEnabled = list.SelectedItem is Choice;
            mode.SelectedIndex = list.SelectedItem is Choice c && Rules.TryGetValue(c.Key, out var value) ? 1 + (int)value : 0;
            selecting = false;
        };
        mode.SelectionChanged += (_, _) =>
        {
            if (selecting || list.SelectedItem is not Choice c) return;
            if (mode.SelectedIndex <= 0) Rules.Remove(c.Key);
            else Rules[c.Key] = (DialogDelivery)(mode.SelectedIndex - 1);
        };
        void Filter()
        {
            list.ItemsSource = choices.Where(c => c.Label.Contains(search.Text, StringComparison.OrdinalIgnoreCase) ||
                c.Key.Contains(search.Text, StringComparison.OrdinalIgnoreCase)).ToList();
            list.SelectedIndex = list.Items.Count > 0 ? 0 : -1;
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        panel.Children.Add(list); Content = panel;
    }
}
