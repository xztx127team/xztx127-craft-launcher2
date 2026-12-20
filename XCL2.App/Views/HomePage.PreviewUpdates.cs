using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Services;
using XCL2.App.Services.Plugins;
using XCL2.Preview;

namespace XCL2.App.Views;

public partial class HomePage
{
    private bool _previewCardUpdatesSubscribed;
    private DispatcherOperation? _homePreviewCardsRequest;
    private (bool HighContrast, string Language, FlowDirection Direction)? _lastHomePluginEnvironment;
    private readonly Dictionary<string, (PreviewCard Card, Button Button, TextBlock Source, TextBlock Title, TextBlock Description)> _homePluginViews = new();

    private void SubscribePreviewCardUpdates()
    {
        if (_previewCardUpdatesSubscribed) return;
        _previewCardUpdatesSubscribed = true;
        PluginPreviewService.Changed += QueueHomePreviewCards;
        _owner.Plugins.Changed += QueueHomePreviewCards;
        _owner.ConfigService.Saved += QueueHomePreviewCards;
        ThemeService.AppearanceChanged += QueueHomePreviewCards;
        LocalizationService.LanguageChanged += QueueHomePreviewCards;
        SystemParameters.StaticPropertyChanged += HomePluginSystemAppearanceChanged;
        QueueHomePreviewCards();
    }

    private void UnsubscribePreviewCardUpdates()
    {
        if (!_previewCardUpdatesSubscribed) return;
        _previewCardUpdatesSubscribed = false;
        PluginPreviewService.Changed -= QueueHomePreviewCards;
        _owner.Plugins.Changed -= QueueHomePreviewCards;
        _owner.ConfigService.Saved -= QueueHomePreviewCards;
        ThemeService.AppearanceChanged -= QueueHomePreviewCards;
        LocalizationService.LanguageChanged -= QueueHomePreviewCards;
        SystemParameters.StaticPropertyChanged -= HomePluginSystemAppearanceChanged;
        if (_homePreviewCardsRequest?.Status == DispatcherOperationStatus.Pending) _homePreviewCardsRequest.Abort();
        _homePreviewCardsRequest = null;
    }

    private void HomePluginSystemAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) QueueHomePreviewCards();
    }

    private void QueueHomePreviewCards()
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.BeginInvoke(new Action(QueueHomePreviewCards));
            return;
        }
        if (!IsLoaded || !IsVisible || !_owner.IsNativePreviewOpen || _homePreviewCardsRequest?.Status == DispatcherOperationStatus.Pending) return;
        _homePreviewCardsRequest = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _homePreviewCardsRequest = null;
            if (IsLoaded && IsVisible) RefreshHomePreviewCards();
        }));
    }

    private void RefreshHomePreviewCards()
    {
        if (!_owner.IsNativePreviewOpen)
        {
            PreviewPluginHeading.Visibility = Visibility.Collapsed;
            if (_homePluginButtons.Count > 0) { ClearHomePluginCards(); TileGrid.CardsChanged(); }
            _lastPreviewCards = Array.Empty<PreviewCard>();
            _lastPreviewAppearance = null;
            _lastHomePluginEnvironment = null;
            return;
        }
        // The constructor and cached hidden pages need no plugin work. Loaded/visible
        // notifications read the latest snapshot once when the page can actually display it.
        if (!IsLoaded || !IsVisible) return;
        var snapshot = PluginPreviewService.Snapshot();
        bool restricted = _owner.ConfigService.Config.RestrictedMode;
        var environment = (SystemParameters.HighContrast, LocalizationService.CurrentLanguageCode, FlowDirection);
        if (_lastPreviewAppearance == snapshot.Appearance && _lastPreviewRestricted == restricted
            && _lastPreviewCards.SequenceEqual(snapshot.Cards) && _lastHomePluginEnvironment == environment) return;
        bool presentationChanged = _lastPreviewAppearance != snapshot.Appearance || _lastHomePluginEnvironment != environment;
        _lastPreviewAppearance = snapshot.Appearance;
        _lastPreviewCards = snapshot.Cards;
        _lastPreviewRestricted = restricted;
        _lastHomePluginEnvironment = environment;
        PreviewPluginHeading.Visibility = snapshot.Appearance.Title != "XCL2" ? Visibility.Visible : Visibility.Collapsed;
        PreviewPluginHeading.Text = snapshot.Appearance.Title == "XCL2"
            ? Loc.T("Str_Legacy_b5b9c0466074480e", "插件扩展")
            : Loc.F("Str_Legacy_afef2c1aad3b6ad9", "{0} · 插件扩展", snapshot.Appearance.Title);
        PreviewPluginHeading.SetResourceReference(TextBlock.ForegroundProperty, "PreviewPrimaryTextBrush");
        bool structureChanged = false;
        var ids = snapshot.Cards.Select(card => card.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _homePluginViews.Keys.Where(id => !ids.Contains(id)).ToArray())
        {
            TileGrid.Children.Remove(_homePluginViews[id].Button);
            _homePluginButtons.Remove(_homePluginViews[id].Button);
            _homePluginViews.Remove(id); structureChanged = true;
        }
        int firstPluginIndex = TileGrid.Children.Count - _homePluginButtons.Count;
        var ordered = new List<Button>(snapshot.Cards.Length);
        for (int index = 0; index < snapshot.Cards.Length; index++)
        {
            var card = snapshot.Cards[index];
            bool added = !_homePluginViews.TryGetValue(card.Id, out var view);
            if (added)
            {
                var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var source = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
                source.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                var title = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
                title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                var description = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
                description.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                content.Children.Add(source); content.Children.Add(title); content.Children.Add(description);
                var button = new Button { Content = content, Tag = card.Id, Uid = "plugin:" + card.Id,
                    Style = Application.Current.TryFindResource("TileButton") as Style ?? _defaultTileStyle,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 10) };
                button.Click += (_, _) =>
                {
                    if (_homePluginViews.TryGetValue(card.Id, out var current)) NavigatePreviewCard(current.Card.Destination);
                };
                view = (card, button, source, title, description);
                TileGrid.Children.Insert(firstPluginIndex + index, button); structureChanged = true;
            }
            else if (!ReferenceEquals(TileGrid.Children[firstPluginIndex + index], view.Button))
            {
                bool focused = view.Button.IsKeyboardFocusWithin;
                TileGrid.Children.Remove(view.Button); TileGrid.Children.Insert(firstPluginIndex + index, view.Button);
                if (focused) view.Button.Focus();
                structureChanged = true;
            }
            if (added || view.Card != card || presentationChanged)
            {
                view.Source.Text = card.Plugin; view.Title.Text = card.Title; view.Description.Text = card.Description;
                var align = FlowDirection == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left;
                view.Source.TextAlignment = view.Title.TextAlignment = view.Description.TextAlignment = align;
                view.Button.Padding = new Thickness(snapshot.Appearance.Compact ? 14 : 18);
                view.Button.ToolTip = card.Description;
                if (SystemParameters.HighContrast) view.Button.ClearValue(Control.BorderBrushProperty);
                else
                {
                    var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(card.Accent)!);
                    brush.Freeze(); view.Button.BorderBrush = brush;
                }
                AutomationProperties.SetName(view.Button, card.Title);
            }
            view.Button.IsEnabled = !restricted || card.Destination is "home" or "instances" or "ai";
            ordered.Add(view.Button);
            _homePluginViews[card.Id] = (card, view.Button, view.Source, view.Title, view.Description);
        }
        _homePluginButtons.Clear(); _homePluginButtons.AddRange(ordered);
        if (structureChanged) TileGrid.CardsChanged();
        if (structureChanged || presentationChanged) ApplyPreviewHomeViewportMetrics();
    }
}
