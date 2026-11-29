using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace XCL2.App.Views;

public partial class LauncherHelpOverlay : UserControl
{
    private FrameworkElement? _target;
    private Rect _lastHole = Rect.Empty;
    private Size _lastSize, _lastCard;
    private bool _clickSpot;
    internal event Action? Advance, Back, Dismissed;

    public LauncherHelpOverlay()
    {
        InitializeComponent();
        LayoutUpdated += OnLayout;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) return;
            _lastSize = _lastCard = default;
            SizeCard();
            InvalidateMeasure();
        };
        SizeChanged += (_, _) => SizeCard();
    }

    internal void Present(string section, string summary, string method, string primary,
        string? secondary = null, FrameworkElement? target = null, bool clickSpot = false)
    {
        Section.Text = section;
        Summary.Text = summary;
        Method.Text = method;
        Primary.Content = primary;
        Primary.IsEnabled = true;
        Secondary.Content = secondary;
        Secondary.Visibility = secondary == null ? Visibility.Collapsed : Visibility.Visible;
        Choices.Children.Clear();
        _target = target;
        _clickSpot = clickSpot;
        _lastSize = default;
        _lastHole = Rect.Empty;
        _lastCard = default;
        SpotButton.Visibility = Visibility.Collapsed;
        Arrow.Data = null;
        CardScroll.ScrollToTop();
        CardOffset.X = CardOffset.Y = 0;
        Visibility = Visibility.Visible;
        SizeCard();
        InvalidateMeasure();
        Primary.Focus();
    }

    internal void Reset()
    {
        Visibility = Visibility.Collapsed;
        _target = null;
        _clickSpot = false;
        _lastHole = Rect.Empty;
        _lastSize = _lastCard = default;
        Shade.Data = Outline.Data = Arrow.Data = null;
        SpotButton.Visibility = Visibility.Collapsed;
        Choices.Children.Clear();
        CardOffset.X = CardOffset.Y = 0;
    }

    private void SizeCard()
    {
        Card.Width = Math.Clamp(ActualWidth - 24, 1, _target == null ? 460 : 332);
        var available = Math.Max(1, ActualHeight - 20);
        Card.MaxHeight = _target == null ? available : Math.Min(available, Math.Max(136, ActualHeight * .65));
    }

    private void Primary_Click(object sender, RoutedEventArgs e) => Advance?.Invoke();
    private void Secondary_Click(object sender, RoutedEventArgs e) => Back?.Invoke();
    private void Dismiss_Click(object sender, RoutedEventArgs e) => Dismissed?.Invoke();

    private Rect VisibleTarget()
    {
        if (_target is not { IsVisible: true } target || PresentationSource.FromVisual(target) == null ||
            PresentationSource.FromVisual(target) != PresentationSource.FromVisual(this)) return Rect.Empty;
        var bounds = target.TransformToVisual(this).TransformBounds(new Rect(target.RenderSize));
        // A nested ScrollViewer, window zoom or the compact sidebar may clip the target.
        for (DependencyObject? node = target; node is Visual visual; node = VisualTreeHelper.GetParent(node))
        {
            if (visual is FrameworkElement clip && (clip.ClipToBounds || clip is ScrollContentPresenter))
                bounds.Intersect(clip.TransformToVisual(this).TransformBounds(new Rect(clip.RenderSize)));
        }
        if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0) bounds.Inflate(3, 3);
        bounds.Intersect(new Rect(RenderSize));
        return bounds;
    }

    private void OnLayout(object? sender, EventArgs e)
    {
        if (!IsVisible || ActualWidth <= 0 || ActualHeight <= 0) return;
        var hole = VisibleTarget();
        if (hole.Width <= 0 || hole.Height <= 0) hole = Rect.Empty;
        if (hole == _lastHole && RenderSize == _lastSize && Card.RenderSize == _lastCard) return;
        _lastHole = hole;
        _lastSize = RenderSize;
        _lastCard = Card.RenderSize;
        var outer = new RectangleGeometry(new Rect(RenderSize));
        var cutout = hole.IsEmpty ? null : new RectangleGeometry(hole, 8, 8);
        Shade.Data = cutout == null ? outer : new CombinedGeometry(GeometryCombineMode.Exclude, outer, cutout);
        Outline.Data = cutout;
        SpotButton.Visibility = _clickSpot && cutout != null ? Visibility.Visible : Visibility.Collapsed;
        if (_clickSpot && !hole.IsEmpty)
        {
            Canvas.SetLeft(SpotButton, hole.Left);
            Canvas.SetTop(SpotButton, hole.Top);
            SpotButton.Width = hole.Width;
            SpotButton.Height = hole.Height;
        }

        double w = Card.ActualWidth, h = Card.ActualHeight;
        double left = (ActualWidth - w) / 2, top = (ActualHeight - h) / 2;
        Arrow.Data = null;
        if (!hole.IsEmpty)
        {
            const double gap = 26;
            double cx = hole.Left + hole.Width / 2, cy = hole.Top + hole.Height / 2;
            double ClampX(double x) => Math.Clamp(x, 8, Math.Max(8, ActualWidth - w - 8));
            double ClampY(double y) => Math.Clamp(y, 8, Math.Max(8, ActualHeight - h - 8));
            // Prefer a card below the control. On small windows choose the least overlap.
            var positions = new[]
            {
                new Point(ClampX(cx - w / 2), ClampY(hole.Bottom + gap)),
                new Point(ClampX(cx - w / 2), ClampY(hole.Top - gap - h)),
                new Point(ClampX(hole.Right + gap), ClampY(cy - h / 2)),
                new Point(ClampX(hole.Left - gap - w), ClampY(cy - h / 2))
            };
            var padded = hole;
            padded.Inflate(gap - 1, gap - 1);
            var pos = positions.MinBy(p =>
            {
                var overlap = Rect.Intersect(padded, new Rect(p, Card.RenderSize));
                return overlap.IsEmpty ? 0 : overlap.Width * overlap.Height;
            });
            left = pos.X;
            top = pos.Y;
            var start = new Point(Math.Clamp(cx, left, left + w), Math.Clamp(cy, top, top + h));
            var end = new Point(Math.Clamp(start.X, hole.Left, hole.Right), Math.Clamp(start.Y, hole.Top, hole.Bottom));
            var dir = end - start;
            if (dir.Length >= 8)
            {
                dir.Normalize();
                var wing = new Vector(-dir.Y, dir.X) * 4;
                var stem = end - dir * 7;
                var arrow = new StreamGeometry();
                using (var ctx = arrow.Open())
                {
                    ctx.BeginFigure(start, false, false);
                    ctx.LineTo(end, true, false);
                    ctx.BeginFigure(stem + wing, false, false);
                    ctx.LineTo(end, true, false);
                    ctx.LineTo(stem - wing, true, false);
                }
                arrow.Freeze();
                Arrow.Data = arrow;
            }
        }
        CardOffset.X = left - (ActualWidth - w) / 2;
        CardOffset.Y = top - (ActualHeight - h) / 2;
    }
}
