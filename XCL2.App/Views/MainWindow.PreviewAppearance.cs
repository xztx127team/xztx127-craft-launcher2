using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Data;
using System.Windows.Threading;
using XCL2.App.Services;
using XCL2.App.Models;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private readonly PreviewPagePalette _previewPagePalette = new();
    private readonly PreviewLayoutOverrides _previewShellLayout = new();
    private bool _previewAppearanceRefreshQueued;
    private Brush _previewShellBrush = Brushes.Transparent;
    private readonly PreviewStyleResources _previewStyleResources = new();
    private Expander? _previewStatusIsland;
    private TextBlock? _previewIslandDetails;
    private TextBlock? _previewIslandStatus;
    private Border? _previewIslandContainer;
    private ScrollViewer? _previewIslandScroll;
    private bool _previewIslandWasCompact;
    private PreviewStylePreferences? _lastAppliedPreviewDesign;
    private PreviewStylePreferences? _lastAppearanceStyle;
    private long _previewThemeRevision;
    private (bool Enabled, bool Blue, bool Dark, bool HighContrast, bool LowPerformance, bool Compatibility,
        int WallpaperOpacity, long ThemeRevision, string Language)? _lastAppearanceInputs;
    private (PreviewResponsiveLayoutPolicy.ShellLayout Metrics, PreviewBrandStyle Brand,
        FlowDirection Direction, bool DynamicIsland, Border? Island)? _lastHeaderInputs;

    private void PreviewThemeAppearanceChanged()
    {
        _previewThemeRevision++;
        QueuePreviewAppearanceRefresh();
    }

    private void QueuePreviewAppearanceRefresh()
    {
        if (_isWindowClosed || _previewAppearanceRefreshQueued) return;
        _previewAppearanceRefreshQueued = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            _previewAppearanceRefreshQueued = false;
            if (!_isWindowClosed) RefreshPreviewAppearance();
        }));
    }

    private void RefreshPreviewAppearance()
    {
        var config = ConfigService.Config;
        var inputs = (_previewVisualMode, config.PreviewBluePage, ThemeService.CurrentIsDarkMode,
            SystemParameters.HighContrast, config.LowPerformanceMode, WindowsCompatibilityService.Current.IsEnabled,
            ThemeService.WallpaperPanelOpacityPercent, _previewThemeRevision, LocalizationService.CurrentLanguageCode);
        if (_lastAppearanceInputs == inputs && PreviewStylePolicy.Equivalent(_lastAppearanceStyle, config.PreviewStyle)) return;
        _previewStyleResources.Restore();
        _previewPagePalette.Apply(this, _previewVisualMode, ConfigService.Config.PreviewBluePage, ThemeService.CurrentIsDarkMode);
        _previewStyleResources.Apply(this, ConfigService.Config.PreviewStyle, _previewVisualMode, ConfigService.Config.LowPerformanceMode);
        if (_previewVisualMode)
        {
            var shell = TryFindResource(ConfigService.Config.PreviewBluePage ? "PreviewPageBrush" : "SideBrush") as Brush ?? Brushes.Transparent;
            if (SystemParameters.HighContrast) shell = SystemColors.WindowBrush;
            else if (ThemeService.WallpaperPanelOpacityPercent < 100)
            {
                shell = shell.CloneCurrentValue();
                shell.Opacity = ThemeService.WallpaperPanelOpacityPercent / 100d;
                shell.Freeze();
            }
            _previewShellBrush = shell;
        }
        ApplyPreviewStatusIsland();
        ApplyPreviewShellMetrics();
        if (_previewVisualMode && !PreviewStylePolicy.Equivalent(_lastAppliedPreviewDesign, ConfigService.Config.PreviewStyle))
        {
            _lastAppliedPreviewDesign = PreviewStylePolicy.Normalize(ConfigService.Config.PreviewStyle);
            if (!_previewSwitching) RaisePreviewStateChanged();
        }
        _lastAppearanceInputs = inputs;
        _lastAppearanceStyle = PreviewStylePolicy.Normalize(config.PreviewStyle);
        if (!_previewVisualMode)
        {
            _lastHeaderInputs = null;
            if (PreviewPageColorButton.ContextMenu is { } menu) menu.IsOpen = false;
            return;
        }
        PreviewPageColorButton.ToolTip = ConfigService.Config.PreviewBluePage
            ? XCL2.App.Services.Loc.T("Str_Legacy_dfe8e319bf99db79", "页面颜色：蓝色。点击切换为跟随原主题。")
            : XCL2.App.Services.Loc.T("Str_Legacy_31fa04d0bccbf6dc", "页面颜色：跟随原主题。点击可选择蓝色。");
        UpdatePreviewHeaderLayout(AppBodyGrid.ActualWidth > 0 ? AppBodyGrid.ActualWidth : Width);
    }

    private void ApplyPreviewShellMetrics()
    {
        if (!_previewVisualMode) { _previewShellLayout.Restore(); return; }
        var metrics = PreviewResponsiveLayoutPolicy.Shell(AppBodyGrid.ActualWidth, AppBodyGrid.ActualHeight);
        var design = PreviewWorkspaceLayoutPolicy.Resolve(PreviewStylePolicy.Normalize(ConfigService.Config.PreviewStyle).Brand, AppBodyGrid.ActualWidth, AppBodyGrid.ActualHeight);
        _previewShellLayout.TrySet(AppBodyGrid, Panel.BackgroundProperty, _previewShellBrush);
        var radius = PreviewStylePolicy.CardRadius(PreviewStylePolicy.Normalize(ConfigService.Config.PreviewStyle));
        _previewShellLayout.TrySet(SidebarAreaBorder, Border.CornerRadiusProperty, new CornerRadius(radius));
        _previewShellLayout.TrySet(PreviewCategoryBar, Border.CornerRadiusProperty, new CornerRadius(radius));
        _previewShellLayout.TrySet(SidebarAreaBorder, Border.BorderThicknessProperty, new Thickness(1));
        var outer = _sidebarCollapsed ? 6 : metrics.Gutter;
        var sidebarOnRight = SidebarPreferences.SidebarColumn(ConfigService.Config.SidebarPlacement) == 1;
        _previewShellLayout.TrySet(SidebarAreaBorder, MarginProperty,
            sidebarOnRight ? new Thickness(0, metrics.Gutter, outer, metrics.Gutter) : new Thickness(outer, metrics.Gutter, 0, metrics.Gutter));
        _previewShellLayout.TrySet(LaunchGameBtn, Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center);
        var textAlignment = FlowDirection == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left;
        _previewShellLayout.TrySet(LaunchStatusText, TextBlock.TextAlignmentProperty, textAlignment);
        _previewShellLayout.TrySet(LaunchStatusText, MaxHeightProperty, metrics.Compact ? 42d : 80d);
        _previewShellLayout.TrySet(CurrentAccountText, TextBlock.TextAlignmentProperty, textAlignment);
        _previewShellLayout.TrySet(CurrentVersionText, TextBlock.TextAlignmentProperty, textAlignment);
        foreach (var (_, button) in PreviewBuiltInNavigation())
        {
            _previewShellLayout.TrySet(button, Control.HorizontalContentAlignmentProperty,
                _sidebarCollapsed ? HorizontalAlignment.Center : FlowDirection == FlowDirection.RightToLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            _previewShellLayout.TrySet(button, MinHeightProperty, design.NavigationHeight);
        }
    }

    private void UpdatePreviewHeaderLayout(double width)
    {
        if (!_previewVisualMode) return;
        // AppBodyGrid is already measured after the user's layout zoom and OS DPI conversion.
        var metrics = PreviewResponsiveLayoutPolicy.Shell(width, AppBodyGrid.ActualHeight);
        var design = PreviewStylePolicy.Normalize(ConfigService.Config.PreviewStyle);
        var inputs = (metrics, design.Brand, FlowDirection, design.DynamicIsland, _previewIslandContainer);
        if (_lastHeaderInputs == inputs) return;
        _lastHeaderInputs = inputs;
        var stacked = metrics.StackNavigation;
        Grid.SetRow(PreviewCategoryScroll, stacked ? 1 : 0);
        Grid.SetColumn(PreviewCategoryScroll, stacked ? 0 : 1);
        Grid.SetColumnSpan(PreviewCategoryScroll, stacked ? 3 : 1);
        PreviewCategoryScroll.Margin = new Thickness(stacked ? 0 : 12, stacked ? 6 : 0, stacked ? 0 : 12, 0);
        PreviewCategoryScroll.HorizontalContentAlignment = design.Brand == PreviewBrandStyle.Microsoft
            ? FlowDirection == FlowDirection.RightToLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left : HorizontalAlignment.Center;
        PreviewBrandGroup.Visibility = metrics.HideBrand ? Visibility.Collapsed : Visibility.Visible;
        PreviewBrandGroup.MaxWidth = metrics.Compact ? 144 : 180;
        PreviewCategoryBrand.FontSize = metrics.Compact ? 18 : 20;
        PreviewHeaderLayout.ColumnDefinitions[0].Width = stacked ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        PreviewHeaderLayout.ColumnDefinitions[1].Width = stacked ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        PreviewHeaderLayout.ColumnDefinitions[2].Width = GridLength.Auto;
        Grid.SetColumn(PreviewPageColorButton, metrics.HideBrand ? 0 : 2);
        Grid.SetColumnSpan(PreviewPageColorButton, metrics.HideBrand ? 3 : 1);
        PreviewPageColorButton.HorizontalAlignment = metrics.HideBrand ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        PreviewPageColorButton.Margin = new Thickness(0);
        PreviewCategoryBar.Margin = new Thickness(metrics.Gutter, metrics.Compact ? 6 : 8, metrics.Gutter, 0);
        PreviewCategoryBar.Padding = new Thickness(metrics.HeaderPaddingX, metrics.HeaderPaddingY, metrics.HeaderPaddingX, metrics.HeaderPaddingY);
        foreach (var tab in PreviewCategoryTabs.Children.OfType<Button>())
        {
            tab.MinWidth = metrics.TabMinimumWidth;
            tab.Padding = new Thickness(metrics.TabPaddingX, metrics.TabPaddingY, metrics.TabPaddingX, metrics.TabPaddingY);
            tab.FontSize = 13; // Maintain readable text; layout changes before typography is reduced.
            tab.MinHeight = 32;
        }
        if (_previewIslandContainer != null)
        {
            Grid.SetRow(_previewIslandContainer, stacked ? 2 : 1);
            _previewIslandContainer.MaxWidth = metrics.IslandWidth;
            _previewIslandStatus!.MaxWidth = Math.Max(40, metrics.IslandWidth - 96);
            _previewIslandScroll!.MaxHeight = metrics.IslandDetailsHeight;
            if (metrics.Compact && !_previewIslandWasCompact) _previewStatusIsland!.IsExpanded = false;
            _previewIslandWasCompact = metrics.Compact;
            var show = metrics.ShowStatusIsland && design.DynamicIsland;
            _previewIslandContainer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) _previewStatusIsland!.IsExpanded = false;
        }
    }

    private void PreviewPageColor_Click(object sender, RoutedEventArgs e)
    {
        if (!_previewVisualMode || sender is not Button button) return;
        var menu = new ContextMenu { PlacementTarget = button };
        var styleItem = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_ddeda2376bc7f12a", "风格与混搭…") };
        styleItem.Click += (_, _) => PreviewStyleDialog.Show(this);
        menu.Items.Add(styleItem);
        menu.Items.Add(new Separator());
        AddColor(XCL2.App.Services.Loc.T("Str_Legacy_b4f5d7e73e616e1b", "蓝色"), true);
        AddColor(XCL2.App.Services.Loc.T("Str_Legacy_2a706bb92bee3058", "跟随原主题"), false);
        button.ContextMenu = menu;
        PreviewFluentTheme.ApplyTo(menu);
        menu.IsOpen = true;

        void AddColor(string label, bool blue)
        {
            var option = new MenuItem { Header = label, IsCheckable = true, IsChecked = ConfigService.Config.PreviewBluePage == blue };
            option.Click += (_, _) =>
            {
                var previous = ConfigService.Config.PreviewBluePage;
                try
                {
                    ConfigService.Config.PreviewBluePage = blue;
                    RefreshPreviewAppearance();
                    ConfigService.Save();
                }
                catch (Exception ex)
                {
                    ConfigService.Config.PreviewBluePage = previous;
                    RefreshPreviewAppearance();
                    MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_8b0f81268b9a47a0", "保存预览页面颜色失败：{0}", (ex.Message)));
                }
            };
            menu.Items.Add(option);
        }
    }
    private void ApplyPreviewStatusIsland()
    {
        var preferences = PreviewStylePolicy.Normalize(ConfigService.Config.PreviewStyle);
        var metrics = PreviewResponsiveLayoutPolicy.Shell(AppBodyGrid.ActualWidth, AppBodyGrid.ActualHeight);
        bool visible = _previewVisualMode && preferences.DynamicIsland && metrics.ShowStatusIsland;
        if (_previewStatusIsland == null && _previewVisualMode && preferences.DynamicIsland)
        {
            _previewIslandStatus = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            _previewIslandStatus.SetResourceReference(TextBlock.ForegroundProperty, "PreviewIslandTextBrush");
            AutomationProperties.SetLiveSetting(_previewIslandStatus, AutomationLiveSetting.Polite);
            var statusSummary = new MultiBinding { Converter = new PreviewStatusSummaryConverter() };
            statusSummary.Bindings.Add(new Binding(nameof(TextBlock.Text)) { Source = LaunchStatusText });
            statusSummary.Bindings.Add(new Binding(nameof(TextBlock.Text)) { Source = CurrentVersionText });
            _previewIslandStatus.SetBinding(TextBlock.TextProperty, statusSummary);
            _previewIslandStatus.SetBinding(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = _previewIslandStatus });
            _previewIslandDetails = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12,
                LineHeight = 20, Margin = new Thickness(4, 4, 8, 6) };
            _previewIslandDetails.SetResourceReference(TextBlock.ForegroundProperty, "PreviewIslandTextBrush");
            var details = new MultiBinding { StringFormat = "{0}\n{1}\n{2}" };
            details.Bindings.Add(new Binding(nameof(TextBlock.Text)) { Source = CurrentVersionText });
            details.Bindings.Add(new Binding(nameof(TextBlock.Text)) { Source = CurrentAccountText });
            details.Bindings.Add(new Binding(nameof(TextBlock.Text)) { Source = LaunchStatusText });
            _previewIslandDetails.SetBinding(TextBlock.TextProperty, details);
            var islandBody = new StackPanel();
            islandBody.Children.Add(_previewIslandDetails);
            var islandActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            var instances = new Button { MinHeight = 32, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 6, 4) };
            instances.SetResourceReference(ContentControl.ContentProperty, "Str_Nav_Versions");
            instances.SetResourceReference(StyleProperty, "PrimaryButton");
            instances.Click += (_, _) => NavigateToVersions();
            var downloads = new Button { MinHeight = 32, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 0, 4) };
            downloads.SetResourceReference(ContentControl.ContentProperty, "Str_Nav_Download");
            downloads.SetResourceReference(StyleProperty, "PrimaryButton");
            downloads.Click += (_, _) => NavigateToDownloadCenter();
            islandActions.Children.Add(instances); islandActions.Children.Add(downloads); islandBody.Children.Add(islandActions);
            _previewIslandScroll = new ScrollViewer { Content = islandBody,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false, MaxHeight = metrics.IslandDetailsHeight };
            var capsule = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 2, 2, 2) };
            var indicator = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0,0,9,0), VerticalAlignment = VerticalAlignment.Center };
            indicator.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, SystemParameters.HighContrast ? "PreviewIslandTextBrush" : "SuccessTextBrush");
            capsule.Children.Add(indicator);
            capsule.Children.Add(_previewIslandStatus);
            _previewStatusIsland = new Expander
            {
                Header = capsule, Content = _previewIslandScroll,
                Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 5, 12, 5),
                ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_4a2a4f1a416d7cf3", "启动状态 · 展开查看详情；窄小窗口中会自动收起")
            };
            _previewStatusIsland.SetResourceReference(Control.ForegroundProperty, "PreviewIslandTextBrush");
            _previewStatusIsland.SetResourceReference(AutomationProperties.NameProperty, "Str_Preview_LiveSummary");
            _previewIslandContainer = new Border { CornerRadius = new CornerRadius(22), HorizontalAlignment = HorizontalAlignment.Center,
                Child = _previewStatusIsland, Margin = new Thickness(0, 6, 0, 0), MaxWidth = metrics.IslandWidth };
            _previewIslandContainer.Padding = new Thickness(6,2,6,2);
            _previewIslandContainer.BorderThickness = new Thickness(1);
            _previewIslandContainer.SetResourceReference(Border.BorderBrushProperty, "PreviewCardBorderBrush");
            _previewStatusIsland.Expanded += (_, _) => _previewIslandContainer.CornerRadius = new CornerRadius(16);
            _previewStatusIsland.Collapsed += (_, _) => _previewIslandContainer.CornerRadius = new CornerRadius(22);
            _previewIslandContainer.SetResourceReference(Border.BackgroundProperty, "PreviewIslandBrush");
            // Navigation and status stay in measured rows. Details have their own bounded scroll viewport.
            while (PreviewHeaderLayout.RowDefinitions.Count < 3)
                PreviewHeaderLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_previewIslandContainer, metrics.StackNavigation ? 2 : 1); Grid.SetColumnSpan(_previewIslandContainer, 3);
            PreviewHeaderLayout.Children.Add(_previewIslandContainer);
            // The preview Expander template already owns expansion motion. Keeping a
            // second child fade here multiplied opacity and retained a HoldEnd clock.
            _previewStatusIsland.SetResourceReference(DrawerMotionBehavior.EnabledProperty, "PreviewExpansionEnabled");
        }
        if (_previewStatusIsland != null)
        {
            _previewIslandContainer!.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) _previewStatusIsland.IsExpanded = false;
            var islandText = TryFindResource("PreviewIslandTextBrush") as Brush ?? SystemColors.WindowTextBrush;
            var islandBackground = TryFindResource("PreviewIslandBrush") as Brush ?? SystemColors.WindowBrush;
            _previewStatusIsland.Resources["SideBrush"] = islandBackground;
            _previewStatusIsland.Resources["TextPrimaryBrush"] = islandText;
            _previewStatusIsland.Resources["TextSecondaryBrush"] = islandText;
            _previewStatusIsland.Resources["PreviewPrimaryTextBrush"] = islandText;
            _previewStatusIsland.Resources["PreviewSecondaryTextBrush"] = islandText;
        }
        if (_previewVisualMode)
            PreviewCategoryBrand.ToolTip = PreviewStyleText.Name(preferences.Brand) + "\n" + PreviewStyleText.Traits(preferences);
        else PreviewCategoryBrand.ClearValue(ToolTipProperty);
    }

    private sealed class PreviewStatusSummaryConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => values.OfType<string>().Select(value => value.Trim().Replace('\n', ' ').Replace('\r', ' '))
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "XCL2";
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }
}
