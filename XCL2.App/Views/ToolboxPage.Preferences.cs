using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class ToolboxPage
{
    private bool _settingToolVisibility;
    private void ToolboxShowAllTools_Changed(object sender, RoutedEventArgs e)
    {
        if (_settingToolVisibility || ToolboxShowAllToolsCheck == null || AllToolboxItems == null) return;
        _owner.ConfigService.Config.ToolboxPreferencesCustomized = true;
        _owner.ConfigService.Config.ToolboxShowAllTools = ToolboxShowAllToolsCheck.IsChecked == true;
        _owner.ConfigService.Save();
        InitializeToolboxNavigation();
        InitializeToolboxPreferences();
    }
    private void InitializeToolboxPreferences()
    {
        _settingToolVisibility = true;
        ToolboxShowAllToolsCheck.IsChecked = _owner.ConfigService.Config.ToolboxShowAllTools;
        _settingToolVisibility = false;
        ToolboxMoreButton.ContextMenu = CreateToolPreferenceMenu(null);
        // 固定入口只改变位置；收藏保存在独立清单，不改写用户已排好的顺序。
        foreach (var button in PinnedToolboxButtons.Children.OfType<Button>())
            if (button.Tag is int index)
                button.ContextMenu = CreateToolPreferenceMenu(index);
    }

    private ContextMenu CreateToolPreferenceMenu(int? tabIndex)
    {
        var menu = new ContextMenu();
        if (tabIndex is int index)
        {
            var favorite = new MenuItem();
            favorite.Click += (_, _) => ToggleFavoriteTool(index);
            menu.Opened += (_, _) => favorite.Header = _owner.ConfigService.Config.FavoriteToolTabs?.Contains(index) == true
                ? XCL2.App.Services.Loc.T("Str_Legacy_227158b3132cc8f4", "取消收藏此工具") : XCL2.App.Services.Loc.T("Str_Legacy_da13fc4769d62906", "收藏此工具");
            menu.Items.Add(favorite);
            menu.Items.Add(new Separator());
        }
        var recent = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_d058230ae30d3bfb", "记录最近使用的工具"), IsCheckable = true };
        menu.Opened += (_, _) => recent.IsChecked = _owner.ConfigService.Config.EnableRecentToolHistory;
        recent.Click += (_, _) =>
        {
            _owner.ConfigService.Config.EnableRecentToolHistory = recent.IsChecked;
            _owner.ConfigService.Save();
            RefreshToolboxSearch();
        };
        menu.Items.Add(recent);
        var clear = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_ebc6304c926bbadf", "清除工具使用记录") };
        clear.Click += (_, _) =>
        {
            _owner.ConfigService.Config.RecentToolTabs?.Clear();
            _owner.ConfigService.Save();
            RefreshToolboxSearch();
        };
        menu.Opened += (_, _) => clear.IsEnabled = _owner.ConfigService.Config.RecentToolTabs?.Count > 0;
        menu.Items.Add(clear);
        return menu;
    }

    private void ToggleFavoriteTool(int index)
    {
        var cfg = _owner.ConfigService.Config;
        cfg.ToolboxPreferencesCustomized = true;
        cfg.FavoriteToolTabs ??= new();
        if (!cfg.FavoriteToolTabs.Remove(index)) cfg.FavoriteToolTabs.Add(index);
        cfg.FavoriteToolTabs = cfg.FavoriteToolTabs.Where(id => id >= 0 && id < ToolboxTabControl.Items.Count).Distinct().Take(100).ToList();
        _owner.ConfigService.Save();
        RefreshToolboxSearch(index);
    }

    private void RecordToolVisit(int index)
    {
        var cfg = _owner.ConfigService.Config;
        if (!IsLoaded || !cfg.EnableRecentToolHistory || cfg.GuestModeEnabled) return;
        cfg.RecentToolTabs ??= new();
        if (cfg.RecentToolTabs.Count > 0 && cfg.RecentToolTabs[0] == index) return;
        cfg.RecentToolTabs.RemoveAll(id => id == index || id < 0 || id >= ToolboxTabControl.Items.Count);
        cfg.RecentToolTabs.Insert(0, index);
        cfg.RecentToolTabs = cfg.RecentToolTabs.Take(12).ToList();
        _owner.ConfigService.Save();
    }

    private void ToolboxSearchFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AllToolboxItems == null || ToolboxSearchCountText == null) return;
        RefreshToolboxSearch();
    }
}
