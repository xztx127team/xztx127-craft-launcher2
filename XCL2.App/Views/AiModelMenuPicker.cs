using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using XCL2.App.Models;

namespace XCL2.App.Views;

internal sealed class AiModelMenuPicker : StackPanel
{
    private sealed record Row(AiModelDefinition Model)
    {
        public string Label => string.IsNullOrWhiteSpace(Model.ProviderName) ? Model.DisplayName : Model.ProviderName + " · " + Model.DisplayName;
    }
    internal AiModelMenuPicker(IEnumerable<AiModelDefinition> models, string? selected, Action<string> choose, Action close)
    {
        Width = 312;
        UseLayoutRounding = true;
        SetResourceReference(TextBlock.FontFamilyProperty, "AppFontFamily");
        SetResourceReference(TextBlock.ForegroundProperty, "PopupForegroundBrush");
        var rows = models.Select(m => new Row(m)).ToList();
        var search = new TextBox { ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_65e776d728de99c9", "输入模型名称、ID 或供应商筛选；滚轮或方向键切换，Enter 确认。"), MinHeight = 32, Margin = new Thickness(4, 4, 4, 8) };
        var list = new ListBox { DisplayMemberPath = nameof(Row.Label), MaxHeight = 280, MinHeight = 70,
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        search.SetResourceReference(Control.ForegroundProperty, "InputForegroundBrush");
        search.SetResourceReference(Control.BackgroundProperty, "InputBackgroundBrush");
        search.SetResourceReference(TextBox.CaretBrushProperty, "InputForegroundBrush");
        list.SetResourceReference(Control.ForegroundProperty, "PopupForegroundBrush");
        list.SetResourceReference(Control.BackgroundProperty, "PopupSurfaceBrush");
        var rowStyle = new Style(typeof(ListBoxItem), TryFindResource(typeof(ListBoxItem)) as Style);
        rowStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("PopupForegroundBrush")));
        rowStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 8, 10, 8)));
        foreach (var pair in new[] { (IsMouseOverProperty, "HoverForegroundBrush"), (ListBoxItem.IsSelectedProperty, "SelectionForegroundBrush") })
        {
            var trigger = new Trigger { Property = pair.Item1, Value = true };
            trigger.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(pair.Item2)));
            rowStyle.Triggers.Add(trigger);
        }
        list.ItemContainerStyle = rowStyle;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        var empty = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_8af9e1861bcfd40c", "没有匹配的模型"), Visibility = Visibility.Collapsed, Margin = new Thickness(8, 8, 8, 10) };
        empty.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        list.ItemsSource = rows;
        list.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Model.ModelKey, selected, StringComparison.OrdinalIgnoreCase));
        empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        void Commit(Row row)
        {
            choose(row.Model.ModelKey);
            close();
        }
        search.TextChanged += (_, _) =>
        {
            var query = search.Text.Trim();
            list.ItemsSource = rows.Where(r => query.Length == 0 || r.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                || r.Model.Id.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
            list.SelectedItem = list.Items.OfType<Row>().FirstOrDefault(r => r.Model.ModelKey == selected);
            empty.Visibility = list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { close(); e.Handled = true; }
            else if ((e.Key is Key.Up or Key.Down) && list.Items.Count > 0)
            {
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, list.Items.Count - 1);
                list.ScrollIntoView(list.SelectedItem);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && list.Items.Count > 0)
            {
                if (list.SelectedIndex < 0) list.SelectedIndex = 0;
                if (list.SelectedItem is Row row) Commit(row);
                e.Handled = true;
            }
        };
        Loaded += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
        {
            if (IsVisible) search.Focus();
        }));
        list.PreviewMouseWheel += (_, e) =>
        {
            if (list.Items.Count == 0) return;
            list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Delta < 0 ? 1 : -1), 0, list.Items.Count - 1);
            list.ScrollIntoView(list.SelectedItem); e.Handled = true;
        };
        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(list, source) is ListBoxItem { Content: Row row })
            { e.Handled = true; Commit(row); }
        };
        list.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && list.SelectedItem is Row row) { e.Handled = true; Commit(row); } };
        Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_e2924b83756ce893", "搜索模型"), FontSize = 11, Margin = new Thickness(4, 3, 4, 0) });
        Children.Add(search); Children.Add(list); Children.Add(empty);
        Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_c6295583e2f82459", "输入搜索 · 滚轮切换模型 · 点击确认"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8, 4, 4) });
        foreach (var label in Children.OfType<TextBlock>())
            label.SetResourceReference(TextBlock.ForegroundProperty, "PopupForegroundBrush");
    }
}
