using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace XCL2.App.Services;

/// <summary>Sizes embedded dialogs in the host's arranged, already zoomed DIP viewport.</summary>
internal static class OverlayViewportSizing
{
    internal static Size GetAvailable(Window owner, FrameworkElement? content = null)
    {
        var body = owner.FindName("AppBodyGrid") as FrameworkElement;
        var scale = owner.FindName("UiZoomTransform") as ScaleTransform;
        double zoomX = Positive(scale?.ScaleX ?? 1, 1), zoomY = Positive(scale?.ScaleY ?? 1, 1);
        double width = Positive(body?.ActualWidth ?? 0, Positive(owner.ActualWidth, Positive(owner.Width, 854)) / zoomX);
        double height = Positive(body?.ActualHeight ?? 0,
            Math.Max(1, Positive(owner.ActualHeight, Positive(owner.Height, 480)) - 32) / zoomY);
        // MainWindow reserves 16 DIP around OverlayCard; its border consumes another 2 DIP.
        width = Math.Max(1, width - 18);
        height = Math.Max(1, height - 18);

        // PluginOverlayView adds a docked extension region outside the dialog. Account for
        // such earlier docked siblings without measuring from the card's own desired size,
        // which would create a feedback loop when the dialog changes its Width/Height.
        foreach (var sibling in DockedSiblings(content, body))
        {
            if (sibling.Visibility == Visibility.Collapsed) continue;
            if (DockPanel.GetDock(sibling) is Dock.Top or Dock.Bottom) height -= sibling.DesiredSize.Height;
            else width -= sibling.DesiredSize.Width;
        }
        return new Size(Math.Max(1, width), Math.Max(1, height));
    }

    private static IEnumerable<UIElement> DockedSiblings(FrameworkElement? content, FrameworkElement? body)
    {
        for (DependencyObject? current = content; current != null && current != body; current = Parent(current))
        {
            if (Parent(current) is not DockPanel dock || !dock.LastChildFill || dock.Children.Count == 0 ||
                !ReferenceEquals(dock.Children[dock.Children.Count - 1], current)) continue;
            foreach (UIElement sibling in dock.Children)
            {
                if (ReferenceEquals(sibling, current)) break;
                yield return sibling;
            }
        }
    }

    /// <summary>Call once in a dialog constructor. Loaded dialogs follow resize, DPI and UI zoom;
    /// detached/closed layers release the layout subscription and reattach if shown again.</summary>
    internal static void Observe(FrameworkElement content, Window owner, Action<Size> apply)
    {
        Size? previous = null;
        var viewport = owner.FindName("AppBodyGrid") as FrameworkElement ?? owner;
        var zoom = owner.FindName("UiZoomTransform") as ScaleTransform;
        var siblings = new List<FrameworkElement>();
        DispatcherOperation? pending = null;
        bool listening = false;
        void Refresh()
        {
            var available = GetAvailable(owner, content);
            if (previous is { } before && Math.Abs(before.Width - available.Width) < .5
                && Math.Abs(before.Height - available.Height) < .5) return;
            previous = available;
            apply(available);
        }
        void Schedule()
        {
            if (!listening || !content.IsVisible || pending != null) return;
            pending = content.Dispatcher.InvokeAsync(() =>
            {
                pending = null;
                if (listening && content.IsVisible) Refresh();
            }, DispatcherPriority.Loaded);
        }
        void SizeChanged(object sender, SizeChangedEventArgs e) => Schedule();
        void ZoomChanged(object? sender, EventArgs e) => Schedule();
        void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (content.IsVisible) Schedule();
            else { pending?.Abort(); pending = null; }
        }
        content.Loaded += (_, _) =>
        {
            if (listening) return;
            listening = true;
            viewport.SizeChanged += SizeChanged;
            if (zoom != null) zoom.Changed += ZoomChanged;
            siblings.AddRange(DockedSiblings(content, viewport).OfType<FrameworkElement>());
            foreach (var sibling in siblings)
            {
                sibling.SizeChanged += SizeChanged;
                sibling.IsVisibleChanged += VisibilityChanged;
            }
            content.IsVisibleChanged += VisibilityChanged;
            Schedule();
        };
        content.Unloaded += (_, _) =>
        {
            listening = false;
            pending?.Abort();
            pending = null;
            viewport.SizeChanged -= SizeChanged;
            if (zoom != null) zoom.Changed -= ZoomChanged;
            foreach (var sibling in siblings)
            {
                sibling.SizeChanged -= SizeChanged;
                sibling.IsVisibleChanged -= VisibilityChanged;
            }
            siblings.Clear();
            content.IsVisibleChanged -= VisibilityChanged;
        };
        Refresh();
    }

    private static double Positive(double value, double fallback) => double.IsFinite(value) && value > 0 ? value : fallback;
    private static DependencyObject? Parent(DependencyObject value) =>
        value is Visual ? VisualTreeHelper.GetParent(value) ?? (value as FrameworkElement)?.Parent
            : (value as FrameworkElement)?.Parent;
}
