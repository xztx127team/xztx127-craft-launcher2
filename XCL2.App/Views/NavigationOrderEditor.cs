using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class NavigationOrderEditor : OverlayDialogControl
{
    private sealed record Entry(string Key, string Label);
    private readonly ObservableCollection<Entry> _items;
    internal List<string> Order => _items.Select(item => item.Key).ToList();

    internal NavigationOrderEditor(string title, IEnumerable<string> order,
        IReadOnlyList<(string Key, string? ResourceKey, string DefaultText)>? definitions = null)
    {
        definitions ??= SidebarPreferences.Labels;
        Entry Describe(string key)
        {
            var definition = definitions.First(item => item.Key == key);
            return new Entry(key, definition.ResourceKey == null ? definition.DefaultText
                : Loc.T(definition.ResourceKey, definition.DefaultText));
        }
        _items = new(SidebarPreferences.NormalizeOrder(order, definitions).Select(Describe));
        var panel = new DockPanel { Margin = new Thickness(20), MinWidth = 280, MaxWidth = 460 };
        var heading = new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading);
        var hint = new TextBlock { Text = "拖动条目或使用上移、下移调整顺序。隐藏条目会保留位置。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        DockPanel.SetDock(hint, Dock.Top); panel.Children.Add(hint);
        var list = new ListBox { ItemsSource = _items, DisplayMemberPath = nameof(Entry.Label), Height = 300, AllowDrop = true };
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions);
        void Add(string label, Action action)
        {
            var button = new Button { Content = label, Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0, 0, 6, 6) };
            button.Click += (_, _) => action(); actions.Children.Add(button);
        }
        void Move(int delta)
        {
            int index = list.SelectedIndex, target = index + delta;
            if (index < 0 || target < 0 || target >= _items.Count) return;
            _items.Move(index, target); list.SelectedIndex = target; list.ScrollIntoView(list.SelectedItem);
        }
        Add("上移", () => Move(-1)); Add("下移", () => Move(1));
        Add("恢复默认", () => { _items.Clear(); foreach (var key in SidebarPreferences.NormalizeOrder(null, definitions)) _items.Add(Describe(key)); list.SelectedIndex = 0; });
        Add("取消", () => CloseWith(false)); Add("确定", () => CloseWith(true));
        Point start = default;
        Entry? dragged = null;
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(list);
            dragged = (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListBoxItem)?.Content as Entry;
        };
        list.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || dragged == null) return;
            var point = e.GetPosition(list);
            if (Math.Abs(point.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(point.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var item = dragged; dragged = null;
            DragDrop.DoDragDrop(list, new DataObject(typeof(Entry), item), DragDropEffects.Move);
        };
        list.Drop += (_, e) =>
        {
            if (e.Data.GetData(typeof(Entry)) is not Entry source || !_items.Contains(source)) return;
            var destination = (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListBoxItem)?.Content as Entry;
            int target = destination == null ? _items.Count - 1 : _items.IndexOf(destination);
            _items.Move(_items.IndexOf(source), target); list.SelectedItem = source; e.Handled = true;
        };
        panel.Children.Add(list); list.SelectedIndex = 0; Content = panel;
    }
}
