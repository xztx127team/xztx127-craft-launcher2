using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Services;
using XCL2.App.Services.Plugins;
using XCL2.Preview;

namespace XCL2.App.Views;

public partial class PreviewWorkspacePage
{
    private bool _workspaceSubscribed;
    private DispatcherOperation? _workspaceRefreshRequest;
    private bool _workspaceStylePending, _workspaceConfigurationPending, _workspaceLanguagePending, _workspacePluginsPending;
    private bool _pluginHighContrast;
    private readonly Dictionary<string, (PreviewCard Card, Button Button, TextBlock Title, TextBlock Details)> _pluginCardViews = new();

    private void PluginPreviewChanged() => QueueWorkspaceRefresh(plugins: true);

    private void QueueWorkspaceRefresh(bool style = false, bool configuration = false, bool language = false, bool plugins = false)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                _ = Dispatcher.BeginInvoke(new Action(() => QueueWorkspaceRefresh(style, configuration, language, plugins)));
            return;
        }
        _workspaceStylePending |= style;
        _workspaceConfigurationPending |= configuration;
        _workspaceLanguagePending |= language;
        _workspacePluginsPending |= plugins;
        if (!IsLoaded || !IsVisible || _workspaceRefreshRequest?.Status == DispatcherOperationStatus.Pending) return;
        _workspaceRefreshRequest = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _workspaceRefreshRequest = null;
            if (!IsLoaded || !IsVisible) return;
            var refreshStyle = _workspaceStylePending;
            var refreshConfig = _workspaceConfigurationPending;
            var refreshLanguage = _workspaceLanguagePending;
            var refreshPlugins = _workspacePluginsPending;
            _workspaceStylePending = _workspaceConfigurationPending = _workspaceLanguagePending = _workspacePluginsPending = false;
            if (refreshStyle || refreshConfig) ApplyWorkspaceStyle();
            if (refreshLanguage)
            {
                BuildLoaderOptions();
                _appearance = null;
            }
            if (refreshConfig) UpdateAccess();
            if (refreshStyle || refreshConfig || refreshLanguage || refreshPlugins) RefreshPluginCards();
            if (refreshConfig && !_roots.SequenceEqual(ConfiguredRoots(), StringComparer.OrdinalIgnoreCase))
                _ = RefreshLibraryAsync();
            else if (refreshConfig || refreshLanguage) RenderRows();
        }));
    }

    private void CancelWorkspaceRefresh()
    {
        if (_workspaceRefreshRequest?.Status == DispatcherOperationStatus.Pending) _workspaceRefreshRequest.Abort();
        _workspaceRefreshRequest = null;
        _workspaceStylePending = _workspaceConfigurationPending = _workspaceLanguagePending = _workspacePluginsPending = false;
    }

    private void RefreshWorkspacePluginCards()
    {
        if (!IsLoaded || !IsVisible) return;
        var snapshot = PluginPreviewService.Snapshot();
        bool highContrast = SystemParameters.HighContrast;
        if (_appearance == snapshot.Appearance && _cards.SequenceEqual(snapshot.Cards) && _pluginHighContrast == highContrast) return;
        bool updateAppearance = _appearance != snapshot.Appearance || _pluginHighContrast != highContrast
            || (_cards.Length == 0) != (snapshot.Cards.Length == 0);
        bool compactChanged = _appearance?.Compact != snapshot.Appearance.Compact;
        _appearance = snapshot.Appearance;
        _cards = snapshot.Cards;
        _pluginHighContrast = highContrast;
        if (updateAppearance)
        {
            Brand.Text = _appearance.Title;
            Brand.Visibility = _appearance.Title == "XCL2" ? Visibility.Collapsed : Visibility.Visible;
            if (!highContrast && _appearance != new PreviewAppearance()) BrandAccent.Background = PluginAccent(_appearance.Accent);
            else BrandAccent.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            PluginSection.Header = _appearance.Title == "XCL2" ? Loc.T("Str_Preview_Plugins", "扩展") : _appearance.Title;
            if (!highContrast && _cards.Length > 0) PluginSection.BorderBrush = PluginAccent(_appearance.Accent);
            else PluginSection.ClearValue(Control.BorderBrushProperty);
        }
        if (compactChanged) ArrangeColumns();
        PluginSection.Visibility = _cards.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var currentIds = _cards.Select(card => card.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _pluginCardViews.Keys.Where(id => !currentIds.Contains(id)).ToArray())
        {
            PluginLinks.Children.Remove(_pluginCardViews[id].Button);
            _pluginCardViews.Remove(id);
        }
        for (int index = 0; index < _cards.Length; index++)
        {
            var card = _cards[index];
            bool added = !_pluginCardViews.TryGetValue(card.Id, out var view);
            if (added)
            {
                var title = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
                var details = new TextBlock { TextWrapping = TextWrapping.Wrap };
                details.SetResourceReference(StyleProperty, "WorkspaceDetail");
                var panel = new StackPanel(); panel.Children.Add(title); panel.Children.Add(details);
                var button = new Button { Uid = card.Id, Content = panel, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 0, 0, 5) };
                button.Click += (_, _) => { if (button.Tag is string destination) OpenCardDestination(destination); };
                view = (card, button, title, details);
                PluginLinks.Children.Insert(index, button);
            }
            else if (!ReferenceEquals(PluginLinks.Children[index], view.Button))
            {
                bool focused = view.Button.IsKeyboardFocusWithin;
                PluginLinks.Children.Remove(view.Button); PluginLinks.Children.Insert(index, view.Button);
                if (focused) view.Button.Focus();
            }
            if (added || view.Card != card || updateAppearance)
            {
                view.Title.Text = card.Title;
                view.Details.Text = card.Description;
                view.Details.Visibility = string.IsNullOrWhiteSpace(card.Description) ? Visibility.Collapsed : Visibility.Visible;
                view.Button.Tag = card.Destination; view.Button.ToolTip = card.Plugin;
                view.Button.Padding = new Thickness(_appearance.Compact ? 7 : 11);
                if (highContrast) view.Button.ClearValue(Control.BorderBrushProperty);
                else view.Button.BorderBrush = PluginAccent(card.Accent);
                AutomationProperties.SetName(view.Button, card.Title);
            }
            _pluginCardViews[card.Id] = (card, view.Button, view.Title, view.Details);
        }
        UpdateAccess();
    }

    private static Brush PluginAccent(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)!);
        brush.Freeze();
        return brush;
    }
}
