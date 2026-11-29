using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;
using XCL2.App.Services.Plugins;
using XCL2.Preview;

namespace XCL2.App.Views;

public partial class HomePage
{
    private Style? _defaultTileStyle;
    private Style? _defaultLanguageStyle;
    private readonly PreviewLayoutOverrides _previewHomeAlignment = new();
    private readonly DispatcherTimer _previewCardsTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly List<Button> _homePluginButtons = new();
    private PreviewCard[] _lastPreviewCards = Array.Empty<PreviewCard>();
    private PreviewAppearance? _lastPreviewAppearance;
    private bool _lastPreviewRestricted;
    private DispatcherOperation? _previewHomeViewportRequest;
    private Border? _previewLaunchSummary;
    private Grid? _previewSummaryLayout;
    private StackPanel? _previewSummaryText;
    private WrapPanel? _previewSummaryActions;

    private void InitializePreviewHome()
    {
        TileGrid.Configure(_owner.ConfigService, "home", HomeCardKey, HomeCardLabel);
        HomeLayoutEditorHost.Content = new PreviewCardLayoutEditor(TileGrid);
        _defaultTileStyle = LaunchTile.Style;
        _defaultLanguageStyle = LanguageEntryButton.Style;
        _previewCardsTimer.Tick += (_, _) =>
        {
            if (!IsVisible || !IsLoaded) { _previewCardsTimer.Stop(); return; }
            RefreshPreviewCards();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && IsLoaded && _owner.IsNativePreviewOpen)
            { RefreshPreviewCards(); _previewCardsTimer.Start(); }
            else _previewCardsTimer.Stop();
        };
        Unloaded += (_, _) =>
        {
            if (_previewHomeViewportRequest?.Status == DispatcherOperationStatus.Pending) _previewHomeViewportRequest.Abort();
            _previewHomeViewportRequest = null;
        };
        SizeChanged += (_, _) => QueuePreviewHomeViewportRefresh();
        SyncNativePreview();
    }

    private void ApplyPreviewHomeStyles()
    {
        EnsurePreviewLaunchSummary();
        TileGrid.SetActive(_owner.IsNativePreviewOpen);
        HomeLayoutEditorHost.Visibility = _owner.IsNativePreviewOpen ? Visibility.Visible : Visibility.Collapsed;
        _previewLaunchSummary!.Visibility = _owner.IsNativePreviewOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_owner.IsNativePreviewOpen)
        {
            _previewHomeAlignment.TrySet(HomeSurface, Border.CornerRadiusProperty, new CornerRadius(20));
            _previewHomeAlignment.TrySet(HomeContextHint, Border.CornerRadiusProperty, new CornerRadius(12));
            _previewHomeAlignment.TrySet(CapsuleBar, FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            _previewHomeAlignment.TrySet(CapsuleBar, RightAlignedWrapPanel.RowAlignmentProperty, HorizontalAlignment.Center);
            _previewHomeAlignment.TrySet(PreviewPluginHeading, TextBlock.TextAlignmentProperty, FlowDirection == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left);
            foreach (var heading in HomeBodyPanel.Children.OfType<TextBlock>())
                _previewHomeAlignment.TrySet(heading, TextBlock.TextAlignmentProperty, FlowDirection == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left);

            foreach (var tile in new[] { LaunchTile, AccountsTile, DownloadTile, QuickStartTile, ServerManagerTile, SettingsTile })
            {
                // Align labels and badges to one reading edge; keep the full card
                // width available for translated descriptions and narrow layouts.
                _previewHomeAlignment.TrySet(tile, Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch);
                _previewHomeAlignment.TrySet(tile, Control.VerticalContentAlignmentProperty, VerticalAlignment.Center);
                if (tile.Content is not StackPanel content) continue;
                _previewHomeAlignment.TrySet(content, FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
                _previewHomeAlignment.TrySet(content, FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                foreach (var label in content.Children.OfType<TextBlock>())
                {
                    _previewHomeAlignment.TrySet(label, TextBlock.TextAlignmentProperty, FlowDirection == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left);
                    _previewHomeAlignment.TrySet(label, TextBlock.TextWrappingProperty, TextWrapping.Wrap);
                }
                foreach (var badge in content.Children.OfType<Border>())
                {
                    _previewHomeAlignment.TrySet(badge, FrameworkElement.HorizontalAlignmentProperty, FlowDirection == FlowDirection.RightToLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left);
                    _previewHomeAlignment.TrySet(badge, Border.CornerRadiusProperty, new CornerRadius(12));
                    _previewHomeAlignment.TrySet(badge, FrameworkElement.WidthProperty, 44d);
                    _previewHomeAlignment.TrySet(badge, FrameworkElement.HeightProperty, 44d);
                }
            }
        }
        else _previewHomeAlignment.Restore();
        HomeSurface.Padding = new Thickness(_owner.IsNativePreviewOpen ? 24 : 30);
        // StaticResource 会保留本页的旧样式对象；全窗模式切换时显式切换这两类局部样式。
        var tileStyle = _owner.IsNativePreviewOpen
            ? Application.Current.TryFindResource("TileButton") as Style ?? _defaultTileStyle
            : _defaultTileStyle;
        var languageStyle = _owner.IsNativePreviewOpen
            ? Application.Current.TryFindResource("LanguageEntryButtonStyle") as Style ?? _defaultLanguageStyle
            : _defaultLanguageStyle;
        foreach (var tile in new[] { LaunchTile, AccountsTile, DownloadTile, QuickStartTile, ServerManagerTile, SettingsTile })
            tile.Style = tileStyle;
        LanguageEntryButton.Style = languageStyle;
        if (_owner.IsNativePreviewOpen)
        {
            HomeSurface.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
            HomeSurface.BorderThickness = new Thickness(1);
            LaunchTile.SetResourceReference(Button.BackgroundProperty, "GlowSoftBrush");
            LaunchTile.SetResourceReference(Button.BorderBrushProperty, "AccentBrush");
        }
        else
        {
            HomeSurface.ClearValue(Border.BorderBrushProperty);
            HomeSurface.ClearValue(Border.BorderThicknessProperty);
            LaunchTile.ClearValue(Button.BackgroundProperty);
            LaunchTile.ClearValue(Button.BorderBrushProperty);
        }
        RefreshForSizeChange();
        ApplyPreviewHomeViewportMetrics();
    }

    private void QueuePreviewHomeViewportRefresh()
    {
        if (!IsLoaded || _previewHomeViewportRequest?.Status == DispatcherOperationStatus.Pending) return;
        _previewHomeViewportRequest = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _previewHomeViewportRequest = null;
            if (IsLoaded) ApplyPreviewHomeViewportMetrics();
        }));
    }

    private void ApplyPreviewHomeViewportMetrics()
    {
        if (!_owner.IsNativePreviewOpen) return;
        var padding = PreviewResponsiveLayoutPolicy.PagePadding(ActualWidth, ActualHeight);
        _previewHomeAlignment.TrySet(HomeSurface, Border.PaddingProperty, new Thickness(padding));
        var compact = ActualWidth < 700 || ActualHeight < 420;
        var innerWidth = Math.Max(80, ActualWidth - 2 * padding - 18);
        var preferences = PreviewStylePolicy.Normalize(_owner.ConfigService.Config.PreviewStyle);
        var design = PreviewWorkspaceLayoutPolicy.Resolve(preferences.Brand, innerWidth, ActualHeight);
        var rtl = FlowDirection == FlowDirection.RightToLeft;
        _previewHomeAlignment.TrySet(HomeBodyPanel, VerticalAlignmentProperty, VerticalAlignment.Top);
        _previewHomeAlignment.TrySet(HomeBodyPanel, MaxWidthProperty, design.MaximumWidth);
        _previewHomeAlignment.TrySet(TileGrid, System.Windows.Controls.Primitives.UniformGrid.ColumnsProperty, design.Columns);
        _previewHomeAlignment.TrySet(TileGrid, System.Windows.Controls.Primitives.UniformGrid.RowsProperty, 0);
        _previewHomeAlignment.TrySet(TileGrid, MinHeightProperty, 0d);
        _previewHomeAlignment.TrySet(TileGrid, MarginProperty, new Thickness(0));
        foreach (var heading in HomeBodyPanel.Children.OfType<TextBlock>().Where(text => text.FontSize >= 24))
        {
            _previewHomeAlignment.TrySet(heading, TextBlock.FontSizeProperty, compact ? 24d : 28d);
            _previewHomeAlignment.TrySet(heading, TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            _previewHomeAlignment.TrySet(heading, TextBlock.TextAlignmentProperty, design.CenterHeading ? TextAlignment.Center : (FlowDirection == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left));
        }
        foreach (var tile in new[] { LaunchTile, AccountsTile, DownloadTile, QuickStartTile, ServerManagerTile, SettingsTile })
        {
            _previewHomeAlignment.TrySet(tile, Control.PaddingProperty, new Thickness(compact ? 14 : 18));
            _previewHomeAlignment.TrySet(tile, MinHeightProperty, design.TileHeight);
            _previewHomeAlignment.TrySet(tile, MarginProperty, rtl ? new Thickness(design.Gap, 0, 0, design.Gap) : new Thickness(0, 0, design.Gap, design.Gap));
            if (tile.Content is not StackPanel content) continue;
            foreach (var label in content.Children.OfType<TextBlock>().Where(text => text.FontSize < 14))
            {
                _previewHomeAlignment.TrySet(label, TextBlock.FontSizeProperty, 12.5d);
                _previewHomeAlignment.TrySet(label, TextBlock.LineHeightProperty, 19d);
            }
            foreach (var badge in content.Children.OfType<Border>())
            {
                _previewHomeAlignment.TrySet(badge, WidthProperty, compact ? 36d : 44d);
                _previewHomeAlignment.TrySet(badge, HeightProperty, compact ? 36d : 44d);
                _previewHomeAlignment.TrySet(badge, MarginProperty, new Thickness(0, 0, 0, compact ? 8 : 12));
            }
        }
        if (_previewLaunchSummary != null)
        {
            var summaryWidth = _previewLaunchSummary.ActualWidth > 0 ? _previewLaunchSummary.ActualWidth : innerWidth;
            var summaryDesign = PreviewWorkspaceLayoutPolicy.Resolve(preferences.Brand, summaryWidth, ActualHeight);
            _previewLaunchSummary.Padding = new Thickness(summaryDesign.SummaryPadding);
            _previewLaunchSummary.CornerRadius = new CornerRadius(PreviewStylePolicy.CardRadius(preferences));
            _previewLaunchSummary.Margin = new Thickness(0, 0, 0, design.Gap + 6);
            Grid.SetRow(_previewSummaryActions!, summaryDesign.StackSummary ? 1 : 0);
            Grid.SetColumn(_previewSummaryActions!, summaryDesign.StackSummary ? 0 : 1);
            Grid.SetColumnSpan(_previewSummaryText!, summaryDesign.StackSummary ? 2 : 1);
            Grid.SetColumnSpan(_previewSummaryActions!, summaryDesign.StackSummary ? 2 : 1);
            _previewSummaryActions!.HorizontalAlignment = summaryDesign.StackSummary ? HorizontalAlignment.Stretch : rtl ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            _previewSummaryActions.Margin = summaryDesign.StackSummary ? new Thickness(0, 14, 0, 0)
                : rtl ? new Thickness(0, 0, 16, 0) : new Thickness(16, 0, 0, 0);
            foreach (var action in _previewSummaryActions.Children.OfType<Button>())
                action.MaxWidth = Math.Max(40, summaryWidth - summaryDesign.SummaryPadding * 2 - 10);
        }
    }

    private void EnsurePreviewLaunchSummary()
    {
        if (_previewLaunchSummary != null) return;
        _previewSummaryLayout = new Grid();
        _previewSummaryLayout.ColumnDefinitions.Add(new ColumnDefinition());
        _previewSummaryLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _previewSummaryLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _previewSummaryLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _previewSummaryText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        // Share the launcher's already-computed state; no new scanning, polling or account lookup.
        foreach (var (name, size, bold) in new[] { ("CurrentVersionText", 20d, true), ("CurrentAccountText", 13d, false), ("LaunchStatusText", 12d, false) })
        {
            var text = new TextBlock { FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, bold ? 0 : 6, 0, 0) };
            text.SetResourceReference(TextBlock.ForegroundProperty, bold ? "PreviewPrimaryTextBrush" : "PreviewSecondaryTextBrush");
            if (_owner.FindName(name) is TextBlock source)
                text.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = source });
            if (name == "LaunchStatusText") AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
            _previewSummaryText.Children.Add(text);
        }
        _previewSummaryLayout.Children.Add(_previewSummaryText);
        _previewSummaryActions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var launchLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        var launch = new Button { Content = launchLabel, MinHeight = 40, Padding = new Thickness(18, 10, 18, 10), Margin = new Thickness(0, 0, 8, 6) };
        launch.SetResourceReference(StyleProperty, "PrimaryButton");
        if (_owner.FindName("LaunchGameBtn") is Button sourceLaunch)
        {
            launchLabel.SetBinding(TextBlock.TextProperty, new Binding(nameof(Button.Content)) { Source = sourceLaunch });
            launch.SetBinding(IsEnabledProperty, new Binding(nameof(Button.IsEnabled)) { Source = sourceLaunch });
        }
        else launchLabel.SetResourceReference(TextBlock.TextProperty, "Str_Launch_Button");
        launch.Click += (_, args) => _owner.Launch_Click(launch, args);
        var instanceLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        instanceLabel.SetResourceReference(TextBlock.TextProperty, "Str_Preview_OpenLibrary");
        var instances = new Button { Content = instanceLabel, MinHeight = 40, Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 6) };
        instances.Click += (_, _) => _owner.OpenPreviewWorkspace();
        _previewSummaryActions.Children.Add(launch); _previewSummaryActions.Children.Add(instances);
        Grid.SetColumn(_previewSummaryActions, 1); _previewSummaryLayout.Children.Add(_previewSummaryActions);
        _previewLaunchSummary = new Border { Child = _previewSummaryLayout, BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
        _previewLaunchSummary.SizeChanged += (_, _) => QueuePreviewHomeViewportRefresh();
        _previewLaunchSummary.SetResourceReference(EffectProperty, "PreviewCardShadow");
        _previewLaunchSummary.SetResourceReference(Border.BackgroundProperty, "PreviewCardBrush");
        _previewLaunchSummary.SetResourceReference(Border.BorderBrushProperty, "PreviewCardBorderBrush");
        _previewLaunchSummary.SetResourceReference(AutomationProperties.NameProperty, "Str_Preview_LiveSummary");
        TileGrid.Children.Insert(0, _previewLaunchSummary);
    }

    private void RefreshPreviewCards()
    {
        if (!_owner.IsNativePreviewOpen)
        {
            PreviewPluginHeading.Visibility = Visibility.Collapsed;
            ClearHomePluginCards();
            _lastPreviewCards = Array.Empty<PreviewCard>();
            _lastPreviewAppearance = null;
            return;
        }

        var snapshot = PluginPreviewService.Snapshot();
        var restricted = _owner.ConfigService.Config.RestrictedMode;
        PreviewPluginHeading.Visibility = snapshot.Appearance.Title != "XCL2" ? Visibility.Visible : Visibility.Collapsed;
        if (_lastPreviewAppearance == snapshot.Appearance && _lastPreviewRestricted == restricted
            && _lastPreviewCards.SequenceEqual(snapshot.Cards))
        { ApplyPreviewHomeViewportMetrics(); return; }

        _lastPreviewCards = snapshot.Cards;
        _lastPreviewAppearance = snapshot.Appearance;
        _lastPreviewRestricted = restricted;
        PreviewPluginHeading.Text = snapshot.Appearance.Title == "XCL2"
            ? XCL2.App.Services.Loc.T("Str_Legacy_b5b9c0466074480e", "插件扩展") : XCL2.App.Services.Loc.F("Str_Legacy_afef2c1aad3b6ad9", "{0} · 插件扩展", (snapshot.Appearance.Title));
        // Plugin accents remain on the card border; headings use the tested text palette.
        PreviewPluginHeading.SetResourceReference(TextBlock.ForegroundProperty, "PreviewPrimaryTextBrush");
        var focusedCard = _homePluginButtons.FirstOrDefault(button => button.IsKeyboardFocusWithin)?.Tag as string;
        ClearHomePluginCards();
        foreach (var card in snapshot.Cards)
        {
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var source = new TextBlock { Text = card.Plugin, FontSize = 11, TextAlignment = FlowDirection == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
            source.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            content.Children.Add(source);
            var title = new TextBlock { Text = card.Title, FontSize = 15, FontWeight = FontWeights.SemiBold,
                TextAlignment = FlowDirection == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left, TextWrapping = TextWrapping.Wrap };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            content.Children.Add(title);
            var description = new TextBlock { Text = card.Description, FontSize = 12, TextAlignment = FlowDirection == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            description.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            content.Children.Add(description);

            var button = new Button
            {
                Content = content,
                Tag = card.Id,
                Uid = "plugin:" + card.Id,
                Style = Application.Current.TryFindResource("TileButton") as Style ?? _defaultTileStyle,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = snapshot.Appearance.Compact ? new Thickness(14) : new Thickness(18),
                Margin = new Thickness(0, 0, 10, 10),
                BorderBrush = ColorConverter.ConvertFromString(card.Accent) is Color accent
                    ? new SolidColorBrush(accent) : new SolidColorBrush(Colors.ForestGreen),
                IsEnabled = !restricted || card.Destination is "home" or "instances" or "ai",
                ToolTip = card.Description
            };
            button.Click += (_, _) => NavigatePreviewCard(card.Destination);
            AutomationProperties.SetName(button, card.Title);
            TileGrid.Children.Add(button);
            _homePluginButtons.Add(button);
        }
        if (focusedCard != null)
            _homePluginButtons.FirstOrDefault(button => Equals(button.Tag, focusedCard))?.Focus();
        TileGrid.CardsChanged();
        ApplyPreviewHomeViewportMetrics();
    }

    private void ClearHomePluginCards()
    {
        foreach (var button in _homePluginButtons) TileGrid.Children.Remove(button);
        _homePluginButtons.Clear();
    }

    private string HomeCardKey(FrameworkElement card) => card == _previewLaunchSummary ? "summary"
        : card.Uid?.StartsWith("plugin:", StringComparison.Ordinal) == true ? card.Uid : card.Name;

    private string HomeCardLabel(FrameworkElement card)
    {
        if (card == _previewLaunchSummary) return Loc.T("Str_Preview_LiveSummary", "当前实例与启动状态");
        if (card is Button { Content: StackPanel body } && card.Uid?.StartsWith("plugin:", StringComparison.Ordinal) != true)
            return body.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? card.Name;
        return AutomationProperties.GetName(card);
    }

    private void NavigatePreviewCard(string destination)
    {
        // 使用真实页面入口，与原侧边栏、首页磁贴共享业务与权限设置。
        switch (destination)
        {
            case "home": _owner.NavigateToHome(); break;
            case "instances": _owner.NavigateToVersions(); break;
            case "worlds": _owner.NavigateToWorlds(); break;
            case "settings": _owner.NavigateToSettings(); break;
            case "ai": _owner.NavigateToAiAssistant(); break;
            case "downloads": _owner.NavigateToDownloadCenter(); break;
            case "plugins": _owner.OpenPluginManager(); break;
        }
    }
}
