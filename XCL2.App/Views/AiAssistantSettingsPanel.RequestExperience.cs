using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class AiAssistantSettingsPanel
{
    private Dictionary<string, AiModelRequestProfile> _requestProfiles = new();
    private string _diagnosticModelKey = "";
    private bool _disableSearchHint;
    private SearchCompositionGate? _settingsSearchComposition;
    private readonly SettingsScrollHintPolicy _searchHint = new();
    private long _lastScrollInput;
    private DispatcherOperation? _categoryScroll;
    private DispatcherOperation? _revealOperation;
    private int _categoryRevision;
    private static DateTime _lastSearchHintUtc = DateTime.MinValue;
    private readonly DispatcherTimer _searchHintTimer = new() { Interval = TimeSpan.FromSeconds(10) };

    private void InitializeRequestExperience()
    {
        ApplySettingsCategory();
        // The launcher's overlay can measure content at infinite width and height. Fit
        // the complete form to its arranged viewport, keeping search and save reachable.
        if (Application.Current?.MainWindow is MainWindow launcher)
            OverlayViewportSizing.Observe(this, launcher, available =>
            {
                if (Window.GetWindow(this) != launcher) return;
                Width = Math.Min(820, available.Width);
                Height = Math.Min(760, available.Height);
            });
        SizeChanged += (_, _) =>
        {
            var shortWindow = ActualHeight < 360;
            SettingsHeading.Visibility = shortWindow ? Visibility.Collapsed : Visibility.Visible;
            MatchesViewport.MaxHeight = shortWindow ? 42 : 88;
            SettingsNavigationHeader.Padding = shortWindow ? new Thickness(10, 6, 10, 4) : new Thickness(16, 12, 16, 6);
        };
        _settingsSearchComposition = new SearchCompositionGate(SettingsSearchBox, () => true,
            SettingsSearchResults.Children.Clear, UpdateSettingsSearch);
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.F)
            {
                e.Handled = true;
                SearchHint_Search(this, e);
            }
            else if (e.Key == Key.S)
            {
                e.Handled = true;
                if (!e.IsRepeat) TrySaveChanges(closeAfterSave: false);
            }
        };
        SettingsSearchBox.KeyDown += (_, e) =>
        {
            if (_settingsSearchComposition.IsComposing || e.Key is not (Key.Down or Key.Enter)) return;
            // Search must never activate the settings form's default Save button.
            e.Handled = true;
            if (SettingsSearchResults.Children.OfType<Button>().FirstOrDefault() is not { } first) return;
            if (e.Key == Key.Down) first.Focus();
            else first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, first));
        };
        SettingsScroll.PreviewMouseWheel += (_, _) => _lastScrollInput = Environment.TickCount64;
        SettingsScroll.PreviewTouchMove += (_, _) => _lastScrollInput = Environment.TickCount64;
        SettingsScroll.PreviewMouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) _lastScrollInput = Environment.TickCount64; };
        SettingsScroll.PreviewKeyDown += (_, e) =>
        { if (e.Key is Key.PageDown or Key.PageUp or Key.Down or Key.Up or Key.Home or Key.End) _lastScrollInput = Environment.TickCount64; };
        SettingsScroll.ScrollChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, SettingsScroll) || _disableSearchHint || _loading ||
                Math.Abs(e.VerticalChange) < 0.1 || e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) return;
            var now = Environment.TickCount64;
            if (_lastScrollInput == 0 || now - _lastScrollInput > 700 ||
                DateTime.UtcNow - _lastSearchHintUtc < TimeSpan.FromHours(24)) return;
            if (!_searchHint.Observe(now, true)) return;
            SearchHintBubble.Visibility = Visibility.Visible;
            _lastSearchHintUtc = DateTime.UtcNow;
            _searchHintTimer.Start();
        };
        _searchHintTimer.Tick += (_, _) => HideSearchHint();
        Loaded += (_, _) => _searchHint.Reset();
        Unloaded += (_, _) => { CancelCategoryNavigation(); HideSearchHint(); _searchHint.Reset(); _lastScrollInput = 0; };
    }

    private void LoadRequestExperience(AiAssistantConfig config)
    {
        _requestProfiles = (config.ModelRequestProfiles ?? new()).Where(p => p.Value != null)
            .ToDictionary(p => p.Key, p => p.Value.Clone());
        _diagnosticModelKey = config.DiagnosticModelKey;
        _disableSearchHint = config.DisableSettingsSearchHint;
    }

    private void EditModelRequest_Click(object sender, RoutedEventArgs e)
    {
        var config = CaptureUiAsConfig();
        var key = AccountingModelCombo.SelectedValue as string;
        if (string.IsNullOrWhiteSpace(key)) { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_bafc4b503118b8c8", "请先选择要编辑的模型。")); return; }
        var dialog = new AiModelRequestDialog(config, key) { Owner = Window.GetWindow(this) ?? Application.Current.MainWindow };
        var accepted = dialog.ShowDialog();
        if (dialog.AnalysisRequested) _diagnosticModelKey = dialog.DiagnosticModelKey;
        if (accepted == true && dialog.Result != null)
        {
            _requestProfiles[key] = dialog.Result;
            _diagnosticModelKey = dialog.DiagnosticModelKey;
            ToastService.ShowInfo(dialog.ResultWasTested ? XCL2.App.Services.Loc.T("Str_Legacy_2815c252ddaaea70", "此模型规则测试通过，保存 AI 设置后生效。") : XCL2.App.Services.Loc.T("Str_Legacy_28f1a1f6f1ab26be", "文档已更新，保存 AI 设置后生效；请求规则未改变。"));
        }
    }

    private void HideSearchHint() { _searchHintTimer.Stop(); SearchHintBubble.Visibility = Visibility.Collapsed; }
    private void SearchHint_Close(object sender, RoutedEventArgs e) => HideSearchHint();
    private void SearchHint_Search(object sender, RoutedEventArgs e)
    { HideSearchHint(); SettingsSearchBox.Focus(); SettingsSearchBox.SelectAll(); }
    private void SearchHint_Disable(object sender, RoutedEventArgs e)
    { _disableSearchHint = true; HideSearchHint(); ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_40162dec59f61d1c", "本次不再提醒；保存设置后会记住此选择。")); }

    private void SettingsCategory_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (SearchHintBubble == null || !ReferenceEquals(sender, e.OriginalSource)) return;
        ApplySettingsCategory();
    }

    private void CancelCategoryNavigation()
    {
        _categoryRevision++;
        _categoryScroll?.Abort();
        _categoryScroll = null;
        _revealOperation?.Abort();
        _revealOperation = null;
    }

    private void ApplySettingsCategory()
    {
        CancelCategoryNavigation();
        var category = SettingsCategories.SelectedValue as string ?? "Assistant";
        foreach (var section in SettingsSections.Children.OfType<FrameworkElement>())
            section.Visibility = Equals(section.Tag, category) ? Visibility.Visible : Visibility.Collapsed;
        _lastScrollInput = 0;
        _searchHint.Reset();
        HideSearchHint();
        ScrollWheelBehavior.CancelPendingScroll(SettingsScroll);
        SettingsScroll.ScrollToTop();
        var revision = _categoryRevision;
        _categoryScroll = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (revision == _categoryRevision && IsLoaded) SettingsScroll.ScrollToTop();
        }));
    }

    private void ClearSettingsSearch_Click(object sender, RoutedEventArgs e)
    {
        SettingsSearchBox.Clear();
        SettingsSearchBox.Focus();
    }

    private void SettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingsSearchComposition?.IsComposing != true) UpdateSettingsSearch();
    }

    private void UpdateSettingsSearch()
    {
        if (SettingsSearchResults == null || SettingsSections == null) return;
        SettingsSearchResults.Children.Clear();
        var words = SettingsSearchBox.Text.Normalize(System.Text.NormalizationForm.FormKC)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return;

        var matches = new HashSet<(string Category, string Label)>();
        foreach (var section in SettingsSections.Children.OfType<FrameworkElement>())
        {
            if (section.Tag is not string category) continue;
            foreach (var element in SearchableSettings(section))
            {
                var label = element switch
                {
                    TextBlock text => text.Text,
                    CheckBox check => check.Content as string,
                    Button button => button.Content as string,
                    Expander expander => expander.Header as string,
                    _ => null
                };
                if (string.IsNullOrWhiteSpace(label) || label.Length > 200) continue;
                var normalized = label.Normalize(System.Text.NormalizationForm.FormKC);
                if (!words.All(word => normalized.Contains(word, StringComparison.OrdinalIgnoreCase)) ||
                    !matches.Add((category, label))) continue;
                var categoryName = SettingsCategories.Items.OfType<ListBoxItem>().First(i => Equals(i.Tag, category)).Content;
                var result = new Button
                {
                    Content = label.Length > 35 ? label[..35] + "…" : label,
                    ToolTip = $"{categoryName} · {label}",
                    Margin = new Thickness(0, 4, 5, 0),
                    Padding = new Thickness(8, 3, 8, 3)
                };
                result.Click += (_, _) => RevealSetting(category, element);
                SettingsSearchResults.Children.Add(result);
                if (matches.Count >= 8) return;
            }
        }
        if (matches.Count == 0) SettingsSearchResults.Children.Add(new TextBlock
        { Text = Loc.T("Str_Settings_SearchEmpty", "未找到匹配的设置"), Margin = new Thickness(0, 5, 0, 0) });
    }

    // Inspect declarative labels only. Searching the visual tree can enumerate a large
    // provider list and include editor contents or generated rows in the result buttons.
    private static IEnumerable<FrameworkElement> SearchableSettings(FrameworkElement section)
    {
        var pending = new Stack<FrameworkElement>();
        pending.Push(section);
        while (pending.TryPop(out var current))
        {
            // Other categories are collapsed for navigation. Conditional editors inside
            // a category remain subject to their original permission and mode controls.
            if (current != section && current.Visibility == Visibility.Collapsed) continue;
            yield return current;
            switch (current)
            {
                case Panel panel:
                    for (var index = panel.Children.Count - 1; index >= 0; --index)
                        if (panel.Children[index] is FrameworkElement child) pending.Push(child);
                    break;
                case Decorator { Child: FrameworkElement decorated }:
                    pending.Push(decorated);
                    break;
                case ContentControl { Content: FrameworkElement content }:
                    pending.Push(content);
                    break;
            }
        }
    }

    private void RevealSetting(string category, FrameworkElement element)
    {
        SettingsCategories.SelectedValue = category;
        _revealOperation?.Abort();
        var revision = _categoryRevision;
        _lastScrollInput = 0;
        _searchHint.Reset();
        HideSearchHint();
        for (DependencyObject? current = element; current != null; current = SettingsParent(current))
            if (current is Expander expander) expander.IsExpanded = true;

        // A field label often precedes its editor. Give keyboard users the editor without
        // toggling it, selecting a provider or otherwise changing a setting.
        var target = element;
        if (element is TextBlock && element.Parent is Panel panel)
        {
            var next = panel.Children.IndexOf(element) + 1;
            if (next < panel.Children.Count && panel.Children[next] is Control { Focusable: true } editor)
                target = editor;
        }
        _revealOperation = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (revision != _categoryRevision || !Equals(SettingsCategories.SelectedValue, category) || !IsLoaded || !element.IsVisible) return;
            element.BringIntoView();
            if (target.IsEnabled && target.Focusable) target.Focus();
        }));
    }

    private static DependencyObject? SettingsParent(DependencyObject child) => LogicalTreeHelper.GetParent(child)
        ?? (child is Visual ? VisualTreeHelper.GetParent(child) : null);
}
