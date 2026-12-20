using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Text.Json;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private bool _sidebarPreferencesReady;
    private bool _sidebarPreferencesRefreshQueued;
    private string? _appliedSidebarPreferences;
    private string? _appliedNavigationOrder;

    private void InitializeSidebarPreferences()
    {
        _sidebarPreferencesReady = true;
        ConfigService.Saved += QueueSidebarPreferencesRefresh;
        Closed += (_, _) => ConfigService.Saved -= QueueSidebarPreferencesRefresh;
        ApplySidebarCollapsedState(ConfigService.Config.SidebarStartCollapsed);
        // Narrow windows stay as an icon rail until the user opens the drawer.
        _wideSidebarCollapsed = ConfigService.Config.SidebarStartCollapsed;
        if (_compactWindowLayout) ApplySidebarCollapsedState(true);
        ApplySidebarPreferences();
    }

    private void QueueSidebarPreferencesRefresh()
    {
        if (_isWindowClosed || _sidebarPreferencesRefreshQueued) return;
        _sidebarPreferencesRefreshQueued = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _sidebarPreferencesRefreshQueued = false;
            if (!_isWindowClosed) ApplySidebarPreferences();
        }));
    }

    public void ApplySidebarPreferences()
    {
        if (!_sidebarPreferencesReady) return;
        var config = ConfigService.Config;
        var fingerprint = JsonSerializer.Serialize(new
        {
            config.SidebarPlacement, config.SidebarExpandedWidth, config.SidebarLabelFontSize,
            config.SidebarShowNavigationIcons,
            config.SidebarNavigationOrder, config.PreviewNavigationOrder, config.PreviewCategoryOrder,
            Language = LocalizationService.CurrentLanguageCode,
            Labels = config.SidebarLabels.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).ToArray()
        });
        if (fingerprint == _appliedSidebarPreferences) return;
        foreach (var (key, button) in PreviewBuiltInNavigation())
        {
            if (button.Content is not Panel content) continue;
            var label = content.Children.OfType<TextBlock>().FirstOrDefault();
            if (label == null) continue;
            var definition = SidebarPreferences.Labels.FirstOrDefault(item => item.Key == key);
            if (definition.Key == null) continue;
            var custom = config.SidebarLabels.TryGetValue(key, out var value) ? SidebarPreferences.NormalizeLabel(value) : "";
            if (custom.Length > 0) label.Text = custom;
            else if (definition.ResourceKey != null) label.SetResourceReference(TextBlock.TextProperty, definition.ResourceKey);
            else label.Text = definition.DefaultText;
            // Tooltips retain the destination's original help; a renamed label is only presentation.
            label.ToolTip = label.Text;
            AutomationProperties.SetName(button, label.Text);
        }
        ApplyNavigationOrder();
        ApplySidebarCollapsedState(_sidebarCollapsed);
        ApplyResponsiveLayout();
        _appliedSidebarPreferences = fingerprint;
    }

    private void ApplyNavigationOrder()
    {
        var config = ConfigService.Config;
        var requested = _previewVisualMode ? config.PreviewNavigationOrder : config.SidebarNavigationOrder;
        var signature = (_previewVisualMode ? "preview|" : "classic|") + NavButtonsPanel.Children.Count + "|"
            + string.Join("\u001f", requested ?? new()) + "|" + string.Join("\u001f", config.PreviewCategoryOrder ?? new());
        if (signature == _appliedNavigationOrder) return;
        var order = SidebarPreferences.NormalizeOrder(_previewVisualMode
            ? config.PreviewNavigationOrder : config.SidebarNavigationOrder);
        var ranks = order.Select((key, index) => (key, index)).ToDictionary(item => item.key, item => item.index,
            StringComparer.OrdinalIgnoreCase);
        var sorted = NavButtonsPanel.Children.Cast<UIElement>()
            .OrderBy(child => child is FrameworkElement { Tag: string key } && ranks.TryGetValue(key, out var rank)
                ? rank : int.MaxValue).ToArray();
        for (var i = 0; i < sorted.Length; i++)
        {
            if (ReferenceEquals(NavButtonsPanel.Children[i], sorted[i])) continue;
            NavButtonsPanel.Children.Remove(sorted[i]);
            NavButtonsPanel.Children.Insert(i, sorted[i]);
        }
        var categories = SidebarPreferences.NormalizeOrder(config.PreviewCategoryOrder, SidebarPreferences.PreviewCategories);
        var categoryButtons = PreviewCategoryTabs.Children.OfType<Button>()
            .OrderBy(button => categories.IndexOf(button.CommandParameter as string ?? "")).ToArray();
        for (var i = 0; i < categoryButtons.Length; i++)
        {
            if (ReferenceEquals(PreviewCategoryTabs.Children[i], categoryButtons[i])) continue;
            PreviewCategoryTabs.Children.Remove(categoryButtons[i]);
            PreviewCategoryTabs.Children.Insert(i, categoryButtons[i]);
        }
        _appliedNavigationOrder = signature;
    }

    private void ApplySidebarPlacement(bool drawerOpen)
    {
        var contentColumn = SidebarPlacementLayout.Apply(AppBodyGrid, SidebarColumn, SidebarAreaBorder,
            ContentAreaBorder, ConfigService.Config.SidebarPlacement, drawerOpen,
            AiSideDrawerLayer, ReminderBadgeButton, ReminderPanel);
        if (_debugPanel != null) Grid.SetColumn(_debugPanel, contentColumn);
        ResizeDebugPanel();
    }

    private void UpdateSidebarLabelLayout()
    {
        var config = ConfigService.Config;
        foreach (var (_, button) in PreviewBuiltInNavigation())
        {
            if (button.Content is not Panel content) continue;
            var label = content.Children.OfType<TextBlock>().FirstOrDefault();
            var icon = content.Children.OfType<Border>().FirstOrDefault();
            if (label == null || icon == null) continue;
            var showIcon = _sidebarCollapsed || config.SidebarShowNavigationIcons;
            icon.Visibility = showIcon ? Visibility.Visible : Visibility.Collapsed;
            label.Margin = new Thickness(showIcon ? 8 : 0, 0, 0, 0);
            label.Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
            label.MaxWidth = Math.Max(32, SidebarExpandedWidth - SidebarPanel.Margin.Left - SidebarPanel.Margin.Right
                - button.Padding.Left - button.Padding.Right - (showIcon ? 28 : 0) - 4
                - (_previewVisualMode ? SidebarAreaBorder.Margin.Left + SidebarAreaBorder.Margin.Right + 2 : 0));
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            if (config.SidebarLabelFontSize > 0) label.FontSize = config.SidebarLabelFontSize;
            else label.ClearValue(TextBlock.FontSizeProperty);
        }
    }

    public void NavigateToModDownloads(string? minecraftVersion, string? loader)
        => NavigateLazy(() => new DownloadCenterPage(this), page =>
        {
            if (page is DownloadCenterPage downloads) downloads.SelectModCategoryForInstance(minecraftVersion, loader);
        });
}
