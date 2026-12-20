using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class DownloadCenterPage
{
    private sealed record ContextHint(Border Host, TextBlock Text, Button Action);
    private readonly Dictionary<ListBox, ContextHint> _contextHints = new();

    private void InitializeContextHints()
    {
        foreach (var list in new[] { OnlineListBox, ResourceListBox, MapListBox, ModListBox })
        {
            if (list.Parent is not Grid grid) continue;
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            var action = new Button { MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Center,
                Style = Application.Current.TryFindResource("SecondaryButton") as Style };
            action.Click += (_, _) => { if (action.Tag is Action callback) callback(); };
            var stack = new StackPanel();
            stack.Children.Add(text);
            stack.Children.Add(action);
            var host = new Border { Child = stack, Padding = new Thickness(20), MaxWidth = 440,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Tag = false };
            var visibility = new Style(typeof(Border));
            visibility.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
            var empty = new MultiDataTrigger();
            empty.Conditions.Add(new System.Windows.Condition(new System.Windows.Data.Binding(nameof(ItemsControl.HasItems)) { Source = list }, false));
            empty.Conditions.Add(new System.Windows.Condition(new System.Windows.Data.Binding(nameof(Tag)) { Source = host }, true));
            empty.Setters.Add(new Setter(VisibilityProperty, Visibility.Visible));
            visibility.Triggers.Add(empty);
            host.Style = visibility;
            Grid.SetRow(host, Grid.GetRow(list));
            Grid.SetColumn(host, Grid.GetColumn(list));
            grid.Children.Add(host);
            _contextHints[list] = new(host, text, action);
        }
        _mcModHits.CollectionChanged += (_, _) =>
        {
            ModWikiReferenceButton.Visibility = _mcModHits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_mcModHits.Count == 0) McModReferencePopup.IsOpen = false;
        };
        Unloaded += (_, _) => McModReferencePopup.IsOpen = false;
        // 行内点击已有入口也能通过键盘使用；焦点在按钮上时保留按钮自身的 Enter 行为。
        ModListBox.KeyDown += async (_, e) =>
        {
            if (CanOpenWithKeyboard(e) && ModListBox.SelectedItem is UnifiedModItem item)
            { e.Handled = true; await OpenModDetailAsync(item); }
        };
        ResourceListBox.KeyDown += async (_, e) =>
        {
            if (CanOpenWithKeyboard(e) && ResourceListBox.SelectedItem is UnifiedResourceItem item)
            { e.Handled = true; await OpenResourceDetailAsync(item); }
        };
        MapListBox.KeyDown += async (_, e) =>
        {
            if (CanOpenWithKeyboard(e) && MapListBox.SelectedItem is CurseForgeMod item)
            { e.Handled = true; await OpenMapDetailAsync(item); }
        };
        Loaded += (_, _) =>
        {
            PresentationPreferencesService.Changed -= RefreshPresentationText;
            PresentationPreferencesService.Changed += RefreshPresentationText;
            RefreshPresentationText();
        };
        Unloaded += (_, _) => PresentationPreferencesService.Changed -= RefreshPresentationText;
    }

    private void ModWikiReference_Click(object sender, RoutedEventArgs e)
    {
        McModReferencePopup.IsOpen = !McModReferencePopup.IsOpen;
        if (McModReferencePopup.IsOpen) McModListBox.Focus();
    }

    private void McModReference_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        McModReferencePopup.IsOpen = false;
        ModWikiReferenceButton.Focus();
        e.Handled = true;
    }

    private static bool CanOpenWithKeyboard(KeyEventArgs e)
        => !e.Handled && e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None
           && Keyboard.FocusedElement is ListBox or ListBoxItem;

    private void SetContextHint(ListBox list, string? message, string actionLabel = "", Action? action = null)
    {
        if (!_contextHints.TryGetValue(list, out var hint)) return;
        hint.Host.Tag = !string.IsNullOrWhiteSpace(message);
        hint.Text.Text = message ?? "";
        hint.Action.Content = actionLabel;
        hint.Action.Tag = action;
        AutomationProperties.SetName(hint.Action, actionLabel);
        hint.Action.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetVersionCatalogStatus(string? message)
    {
        VersionCatalogStatus.Text = message ?? "";
        VersionCatalogStatus.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateVersionEmptyState(int resultCount, string keyword)
    {
        if (resultCount != 0) SetContextHint(OnlineListBox, null);
        else if (keyword.Length == 0)
            SetContextHint(OnlineListBox, Loc.T("Str_Download_CategoryEmpty", "此版本分类暂无可用版本。"));
        else
            SetContextHint(OnlineListBox, Loc.T("Str_Legacy_1025e82a0d112c84", "没有找到匹配的游戏版本。可以清除搜索词，或切换上方的版本分类。"),
                Loc.T("Str_Legacy_2c41b8daded4b424", "清除搜索词"), ResetVersionSearch);
    }

    private void ResetVersionSearch()
    {
        VersionSearchBox.Clear();
        _versionPageIndex = 0;
        ApplyVersionFilter();
    }

    private void ResetMapSearch()
    {
        MapSearchBox.Clear();
        MapGameVersionBox.Clear();
        _mapPageIndex = 0;
        _debounceTimer.Stop();
        _ = RunMapSearchAsync();
    }

    private void RefreshPresentationText()
    {
        foreach (var item in _online.Concat(_favorites)) item.RefreshPresentationText();
    }
}
