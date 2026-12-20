using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private sealed class SearchText
    {
        private string? _label, _tip;
        private string _normalized = "";

        internal string Read(string label, string? tip)
        {
            if (label != _label || tip != _tip)
            {
                _label = label;
                _tip = tip;
                _normalized = FeatureSearchMatcher.Normalize(label + " " + tip);
            }
            return _normalized;
        }
    }

    private readonly ConditionalWeakTable<FrameworkElement, SearchText> _settingsSearchTexts = new();

    private async Task CollectSettingsSearchMatchesAsync(string[] words, List<FrameworkElement> result, int revision)
    {
        // WPF controls belong to the dispatcher. Yield between batches so further
        // typing, scrolling or navigation can interrupt a broad search.
        var slice = Stopwatch.StartNew();
        PrepareOptionalRows(words);
        if (!_performanceControlsReady && MatchesPerformanceSection(words)) EnsurePerformanceSection();
        foreach (var build in MatchingExperienceGroups(words))
        {
            build();
            if (slice.ElapsedMilliseconds < 6) continue;
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            if (revision != _settingsSearchRevision || !IsLoaded) return;
            slice.Restart();
        }

        var comparer = CultureInfo.CurrentUICulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        var remaining = new Stack<DependencyObject>();
        var children = new List<DependencyObject>();
        remaining.Push(SettingsRootPanel);
        while (remaining.TryPop(out var node))
        {
            if (slice.ElapsedMilliseconds >= 6)
            {
                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                if (revision != _settingsSearchRevision || !IsLoaded) return;
                slice.Restart();
            }
            if (node is UIElement hidden && hidden.Visibility != Visibility.Visible) continue;
            if (node is FrameworkElement element && node is (TextBlock or Control) && !InputExperienceService.GetIsAuxiliary(element))
            {
                var label = SettingsResultLabel(element);
                if (label.Length != 0)
                {
                    var entry = _settingsSearchTexts.GetValue(element, static _ => new SearchText());
                    var text = entry.Read(label, element.ToolTip as string);
                    if (words.All(word => comparer.IndexOf(text, word, options) >= 0)) result.Add(element);
                }
            }

            // Search the editor's label, never its list of values or typed input.
            if (node is SettingsRows rows)
            {
                for (var i = rows.Items.Count - 1; i >= 0; i--) remaining.Push((DependencyObject)rows.Items[i]);
                continue;
            }
            if (node is ItemsControl or TextBox or PasswordBox) continue;
            if (node is Panel panel)
            {
                for (var i = panel.Children.Count - 1; i >= 0; --i) remaining.Push(panel.Children[i]);
            }
            else
            {
                children.Clear();
                foreach (var child in LogicalTreeHelper.GetChildren(node))
                    if (child is DependencyObject item) children.Add(item);
                for (var i = children.Count - 1; i >= 0; --i) remaining.Push(children[i]);
            }
        }
    }
}
