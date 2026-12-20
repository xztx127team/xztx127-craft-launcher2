using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using XCL2.App.Services;
using XCL2.App.Services.Plugins;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private bool _previewVisualMode;
    private bool _previewSwitching;
    private bool _updatingPreviewNavigation;
    private bool _previewNavigationRefreshQueued;
    private DependencyObject? _lastPreviewStyledPage;
    private bool _lastPreviewStyledMode;
    private string? _lastVisiblePreviewCategory;
    private readonly Dictionary<Button, object?> _previewOriginalNavigationTags = new();
    private readonly PreviewNavigationState _previewNavigation = new();
    private readonly List<Action> _previewNavigationUnsubscribe = new();
    public event Action? NativePreviewStateChanged;
    // Public compatibility name now represents the full launcher UI mode.
    public bool IsNativePreviewOpen => _previewVisualMode;
    internal bool CanLaunchFromNativePreview => !_isCancelLaunchState && LaunchGameBtn.IsEnabled
        && DateTime.UtcNow - _lastLaunchClickAtUtc >= LaunchClickCooldown
        && DateTime.UtcNow - _lastLaunchStateSwitchAtUtc >= LaunchStateSwitchGuard;

    private void InitializePreviewVisualMode()
    {
        var contentDescriptor = DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty, typeof(ContentControl));
        if (contentDescriptor != null)
        {
            EventHandler changed = (_, _) => UpdatePreviewNavigationSelection();
            contentDescriptor.AddValueChanged(MainContent, changed);
            Closed += (_, _) => contentDescriptor.RemoveValueChanged(MainContent, changed);
        }
        // The category filter lives on wrappers. Observe real feature/gate values without overwriting them.
        foreach (var (_, button) in PreviewBuiltInNavigation())
        {
            foreach (var property in new[] { UIElement.VisibilityProperty, UIElement.IsEnabledProperty })
            {
                var descriptor = DependencyPropertyDescriptor.FromProperty(property, typeof(Button));
                if (descriptor == null) continue;
                EventHandler changed = (_, _) => QueuePreviewNavigationRefresh();
                descriptor.AddValueChanged(button, changed);
                _previewNavigationUnsubscribe.Add(() => descriptor.RemoveValueChanged(button, changed));
            }
        }
        ConfigService.Saved += QueuePreviewNavigationRefresh;
        ConfigService.Saved += QueuePreviewAppearanceRefresh;
        ThemeService.AppearanceChanged += PreviewThemeAppearanceChanged;
        LocalizationService.LanguageChanged += QueuePreviewAppearanceRefresh;
        PropertyChangedEventHandler highContrastChanged = (_, args) =>
        {
            if (args.PropertyName == nameof(SystemParameters.HighContrast)) QueuePreviewAppearanceRefresh();
        };
        SystemParameters.StaticPropertyChanged += highContrastChanged;
        PluginUiContributionRegistry.Changed += QueuePreviewNavigationRefresh;
        Closed += (_, _) =>
        {
            ConfigService.Saved -= QueuePreviewNavigationRefresh;
            ConfigService.Saved -= QueuePreviewAppearanceRefresh;
            ThemeService.AppearanceChanged -= PreviewThemeAppearanceChanged;
            LocalizationService.LanguageChanged -= QueuePreviewAppearanceRefresh;
            SystemParameters.StaticPropertyChanged -= highContrastChanged;
            _previewStyleResources.Restore();
            _previewPagePalette.Restore();
            PluginUiContributionRegistry.Changed -= QueuePreviewNavigationRefresh;
            foreach (var unsubscribe in _previewNavigationUnsubscribe) unsubscribe();
            _previewNavigationUnsubscribe.Clear();
        };
        if (ConfigService.Config.PreviewModeEnabled || App.StartupArgs.EnterPreviewMode) SetPreviewVisualMode(true, persist: false);
    }
    public bool OpenPreviewVisualMode()
    {
        if (_previewVisualMode) return true;
        if (!PreviewStyleDialog.Show(this, enteringPreview: true)) return false;
        return SetPreviewVisualMode(true);
    }
    internal void OpenPreviewWorkspace()
    {
        if (MainContent.Content is PreviewWorkspacePage) return;
        NavigateLazy(() => new PreviewWorkspacePage(this));
    }

    internal void NavigateToPreviewCapture() => NavigateToToolboxTab(CaptureToolPolicy.TabIndex);

    public void CloseNativePreview() => SetPreviewVisualMode(false);

    private bool SetPreviewVisualMode(bool enabled, bool persist = true)
    {
        Dispatcher.VerifyAccess();
        if (_previewSwitching) return false;
        if (_previewVisualMode == enabled) return true;
        bool previous = _previewVisualMode;
        bool previousConfig = ConfigService.Config.PreviewModeEnabled;
        var focused = IsKeyboardFocusWithin ? Keyboard.FocusedElement as UIElement : null;
        _previewSwitching = true;
        try
        {
            DownloadQueuePopup.IsOpen = false;
            // WPF presents this dispatcher turn together. Keep the window and its z-order in place.
            PreviewFluentTheme.SetEnabled(enabled, this);
            _lastPreviewStyledPage = MainContent.Content as DependencyObject;
            _lastPreviewStyledMode = enabled;
            _previewVisualMode = enabled;
            ApplyPreviewLayout();
            ThemeService.ApplyFontFamily(ConfigService.Config.AppFontFamily);
            if (persist) { ConfigService.Config.PreviewModeEnabled = enabled; ConfigService.Save(); }
            RaisePreviewStateChanged();
            return true;
        }
        catch (Exception ex)
        {
            _previewVisualMode = previous;
            ConfigService.Config.PreviewModeEnabled = previousConfig;
            try
            {
                PreviewFluentTheme.SetEnabled(previous, this);
                _lastPreviewStyledPage = MainContent.Content as DependencyObject;
                _lastPreviewStyledMode = previous;
                ApplyPreviewLayout();
                ThemeService.ApplyFontFamily(ConfigService.Config.AppFontFamily);
                if (persist) ConfigService.Save();
            }
            catch (Exception restoreError) { LauncherLogService.AppendLine("[界面切换恢复] " + restoreError); }
            RaisePreviewStateChanged();
            LauncherLogService.AppendLine("[新界面预览] " + ex);
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_ab816505a609ac0a", "新界面切换失败，已恢复原界面：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Legacy_53c303af1404da92", "新界面预览"));
            return false;
        }
        finally
        {
            _previewSwitching = false;
            if (IsActive && !IsKeyboardFocusWithin && focused is { IsVisible: true, IsEnabled: true })
                focused.Focus();
        }
    }
    private void ApplyPreviewLayout()
    {
        double height = WindowChromeService.IsFullScreen ? 0 : _previewVisualMode ? 40 : 32;
        TitleBarRow.Height = new GridLength(height);
        CustomTitleBar.Visibility = WindowChromeService.IsFullScreen ? Visibility.Collapsed : Visibility.Visible;
        if (WindowChrome.GetWindowChrome(this) is { } chrome)
        {
            if (chrome.IsFrozen) { chrome = (WindowChrome)chrome.Clone(); WindowChrome.SetWindowChrome(this, chrome); }
            chrome.CaptionHeight = height;
        }
        PreviewCategoryBar.Visibility = _previewVisualMode ? Visibility.Visible : Visibility.Collapsed;
        ApplySidebarCollapsedState(_sidebarCollapsed);
        MaximizeRestoreButton.Visibility = Visibility.Visible;
        if (!WindowChromeService.IsFullScreen) ResizeMode = ResizeMode.CanResize;
        UpdatePreviewNavigationSelection();
        ApplyResponsiveLayout();
        RefreshPreviewAppearance();
    }

    private IEnumerable<(string Page, Button Button)> PreviewBuiltInNavigation()
    {
        foreach (var host in NavButtonsPanel.Children.OfType<Border>())
            if (host.Tag is string page && host.Child is Button button) yield return (page, button);
    }

    private void AddPreviewPluginNavigationButton(Button button, string id)
    {
        _appliedNavigationOrder = null;
        button.CommandParameter = "plugin:" + id;
        NavButtonsPanel.Children.Add(new Border { Tag = "plugin:" + id, Child = button,
            Visibility = !_previewVisualMode || _previewNavigation.Category == "settings" ? Visibility.Visible : Visibility.Collapsed });
    }

    private void RemovePreviewPluginNavigationButton(Button button)
    {
        _appliedNavigationOrder = null;
        if (button.Parent is Border host && host.Parent == NavButtonsPanel) NavButtonsPanel.Children.Remove(host);
        else NavButtonsPanel.Children.Remove(button);
    }

    private void QueuePreviewNavigationRefresh()
    {
        if (_isWindowClosed || _previewNavigationRefreshQueued) return;
        _previewNavigationRefreshQueued = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            _previewNavigationRefreshQueued = false;
            if (!_isWindowClosed) UpdatePreviewNavigationSelection();
        }));
    }

    private void PrepareContentEntrance(UIElement nextPage)
    {
        if (!_previewVisualMode || CurrentPreviewPage() is not { } from || PreviewPageFor(nextPage) is not { } to)
        {
            UiAnimationHelper.PrepareEntrance(MainContent);
            return;
        }
        var order = PreviewBuiltInNavigation().Select(item => item.Page).ToList();
        int oldIndex = order.IndexOf(from), newIndex = order.IndexOf(to);
        bool sideways = oldIndex >= 0 && newIndex >= 0 && oldIndex != newIndex &&
            PreviewNavigationState.CategoryForPage(from) == PreviewNavigationState.CategoryForPage(to);
        UiAnimationHelper.PrepareEntrance(MainContent, depth: sideways ? 2 : 1,
            direction: newIndex < oldIndex ? -1 : 1);
    }

    private string? CurrentPreviewPage() => PreviewPageFor(MainContent.Content);
    private string? PreviewPageFor(object? content) => content?.GetType().Name switch
    {
        "HomePage" => "home", "VersionSelectPage" or "PreviewWorkspacePage" => "instances",
        "DownloadCenterPage" or "ModDetailPage" => "downloads",
        "MultiplayerPage" => "multiplayer", "WorldArchivePage" => "worlds",
        "ModManagerPage" => "mods", "ServerManagerPage" => "servers",
        "ToolboxPage" => "toolbox", "BedrockPage" => "bedrock",
        "AboutHelpPage" => "about", "LoginPage" => "accounts",
        "SettingsPage" => "settings", "MorePage" => "more", "LogsPage" => "logs",
        "AiAssistantPanel" => "ai", "PluginApiDocumentationPage" => "api",
        null => null,
        _ => _activePluginPage == null ? null : "plugin:" + _activePluginPage
    };

    private void PreviewCategoryTabs_KeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || Keyboard.FocusedElement is not Button current)
            return;
        var tabs = PreviewCategoryTabs.Children.OfType<Button>().Where(tab => tab.IsVisible && tab.IsEnabled).ToList();
        int index = tabs.IndexOf(current);
        if (index < 0) return;
        int forward = PreviewCategoryTabs.FlowDirection == FlowDirection.RightToLeft ? -1 : 1;
        int next = e.Key switch
        {
            Key.Left => (index - forward + tabs.Count) % tabs.Count,
            Key.Right => (index + forward + tabs.Count) % tabs.Count,
            Key.Home => 0,
            Key.End => tabs.Count - 1,
            _ => -1
        };
        if (next < 0) return;
        // Moving focus previews a destination. Space or Enter invokes the normal navigation guards.
        tabs[next].Focus();
        tabs[next].BringIntoView();
        e.Handled = true;
    }

    private void PreviewCategory_Click(object sender, RoutedEventArgs e)
    {
        if (!_previewVisualMode || sender is not Button { CommandParameter: string category }) return;
        var available = PreviewBuiltInNavigation().Where(item => item.Button.Visibility == Visibility.Visible && item.Button.IsEnabled).ToArray();
        var destination = _previewNavigation.SelectCategory(category, available.Select(item => item.Page));
        if (destination == null) return;
        UpdatePreviewNavigationSelection(synchronizePage: false);
        var target = available.FirstOrDefault(item => item.Page == destination).Button;
        if (target != null && CurrentPreviewPage() != destination)
            target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        // Original navigation may be cancelled by the unsaved-settings dialog or an agreement gate.
        // Observe the actual page after the handler; a pending async page keeps the selected category.
        UpdatePreviewNavigationSelection();
    }

    private void UpdatePreviewNavigationSelection(bool synchronizePage = true)
    {
        if (_updatingPreviewNavigation) return;
        _updatingPreviewNavigation = true;
        try
        {
            ApplyNavigationOrder();
            var active = CurrentPreviewPage();
            if (synchronizePage) _previewNavigation.ObservePage(active);
            var entries = PreviewBuiltInNavigation().ToArray();
            foreach (var host in NavButtonsPanel.Children.OfType<Border>())
                if (host.Tag is string pageKey)
                    host.Visibility = !_previewVisualMode || PreviewNavigationState.CategoryForPage(pageKey) == _previewNavigation.Category
                        ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (pageKey, button) in entries)
                SetPreviewNavigationTag(button, pageKey == active);
            foreach (var categoryButton in PreviewCategoryTabs.Children.OfType<Button>())
            {
                if (categoryButton.CommandParameter is not string category) continue;
                bool selectedCategory = category == _previewNavigation.Category;
                bool previouslySelected = Equals(categoryButton.Tag, "PreviewSelected");
                SetPreviewNavigationTag(categoryButton, selectedCategory);
                if (_previewVisualMode && selectedCategory && !previouslySelected)
                    categoryButton.SetResourceReference(AutomationProperties.ItemStatusProperty, "Str_Legacy_60a4ff74899dd85c");
                else if ((!_previewVisualMode || !selectedCategory) && previouslySelected)
                    categoryButton.ClearValue(AutomationProperties.ItemStatusProperty);
                categoryButton.IsEnabled = entries.Any(item => PreviewNavigationState.CategoryForPage(item.Page) == category &&
                    item.Button.Visibility == Visibility.Visible && item.Button.IsEnabled);
            }
            if (_previewVisualMode && _lastVisiblePreviewCategory != _previewNavigation.Category)
            {
                _lastVisiblePreviewCategory = _previewNavigation.Category;
                var selected = PreviewCategoryTabs.Children.OfType<Button>()
                    .FirstOrDefault(button => button.CommandParameter as string == _previewNavigation.Category);
                // Keep the active group reachable when the top navigation has horizontal scrolling.
                if (selected != null)
                {
                    LogoText.SetBinding(TextBlock.TextProperty, new Binding(nameof(Button.Content)) { Source = selected });
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                        new Action(() => { if (_previewVisualMode && selected.IsVisible) selected.BringIntoView(); }));
                }
            }
            if (!_previewVisualMode)
            {
                LogoText.Text = "XCL2";
                _lastVisiblePreviewCategory = null;
                _previewOriginalNavigationTags.Clear();
            }
            // Loaded class handlers migrate controls added later. Gating changes and
            // unrelated saves must not walk an unchanged page's entire visual/logical tree.
            if (MainContent.Content is DependencyObject page &&
                (!ReferenceEquals(page, _lastPreviewStyledPage) || _lastPreviewStyledMode != _previewVisualMode))
            {
                PreviewFluentTheme.ApplyTo(page);
                _lastPreviewStyledPage = page;
                _lastPreviewStyledMode = _previewVisualMode;
            }
        }
        finally { _updatingPreviewNavigation = false; }
    }

    private void SetPreviewNavigationTag(Button button, bool selected)
    {
        if (_previewVisualMode)
        {
            if (!_previewOriginalNavigationTags.ContainsKey(button)) _previewOriginalNavigationTags[button] = button.Tag;
            var desired = selected ? "PreviewSelected" : _previewOriginalNavigationTags[button];
            if (!Equals(button.Tag, desired)) button.Tag = desired;
        }
        else if (_previewOriginalNavigationTags.TryGetValue(button, out var original) && Equals(button.Tag, "PreviewSelected"))
            button.Tag = original;
    }

    private void NavPlugins_Click(object sender, RoutedEventArgs e) => OpenPluginManager();
    private void RaisePreviewStateChanged()
    {
        if (NativePreviewStateChanged is not { } handlers) return;
        foreach (Action handler in handlers.GetInvocationList())
        {
            try { handler(); }
            catch (Exception ex) { LauncherLogService.AppendLine("[新界面状态同步] " + ex.Message); }
        }
    }
}
