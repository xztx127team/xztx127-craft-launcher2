using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using XCL2.App.Views;

namespace XCL2.App.Services;

internal static class CardHoverGlow
{
    private static bool _enabled;
    private static bool _show;
    private static GlowAdorner? _glow;
    private static WeakReference<DependencyObject>? _lastHit;
    private static bool _pendingHit;
    private static FrameworkElement? _card;
    private static AdornerLayer? _layer;

    static CardHoverGlow()
    {
        EventManager.RegisterClassHandler(typeof(Window), Mouse.PreviewMouseMoveEvent,
            new MouseEventHandler(OnPointerMove), true);
        AnimationSettingsService.Changed += UpdateAvailability;
        SystemParameters.StaticPropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(SystemParameters.HighContrast))
                Application.Current?.Dispatcher.InvokeAsync(UpdateAvailability);
        };
    }

    internal static void Configure(bool enabled)
    {
        _enabled = enabled;
        UpdateAvailability();
    }

    private static void UpdateAvailability()
    {
        _show = _enabled && SurfaceAppearance.PointerAllowed;
        CancelHit();
        Detach();
    }

    private static void OnPointerMove(object sender, MouseEventArgs e)
    {
        if (!_show || e.StylusDevice?.InAir == false)
        {
            CancelHit();
            if (_card != null) Detach();
            return;
        }
        if (_pendingHit) return;
        _pendingHit = true;
        CompositionTarget.Rendering += RenderPointer;
    }

    private static void CancelHit()
    {
        if (!_pendingHit) return;
        CompositionTarget.Rendering -= RenderPointer;
        _pendingHit = false;
    }

    private static void RenderPointer(object? sender, EventArgs e)
    {
        CancelHit();
        if (Mouse.DirectlyOver is not DependencyObject hit)
        {
            Detach();
            return;
        }
        if (_lastHit == null || !_lastHit.TryGetTarget(out var previous) || !ReferenceEquals(previous, hit))
        {
            var target = FindCard(hit);
            if (!ReferenceEquals(_card, target))
            {
                Detach();
                if (target != null) Attach(target);
            }
            _lastHit = new WeakReference<DependencyObject>(hit);
        }
        if (_glow != null && _card != null) _glow.Move(Mouse.GetPosition(_card));
    }

    private static FrameworkElement? FindCard(DependencyObject? element)
    {
        FrameworkElement? fallback = null;
        while (element != null)
        {
            var parent = element is Visual or Visual3D ? VisualTreeHelper.GetParent(element)
                : element is FrameworkContentElement content ? content.Parent : LogicalTreeHelper.GetParent(element);
            if (element is FrameworkElement candidate)
            {
                if (parent is PreviewCardBoard || candidate.Name.EndsWith("Card", StringComparison.Ordinal)
                    || candidate.Name is "TileBorder" or "QuickTools") return candidate;
                if (candidate.Style is { } style && candidate is Border or Button)
                {
                    var keys = candidate is Button ? TileStyles : CardStyles;
                    foreach (var key in keys)
                        if (ReferenceEquals(style, candidate.TryFindResource(key))) return candidate;
                }
                if (fallback == null && candidate is Border border && border.CornerRadius.TopLeft >= 4 &&
                    border.ActualWidth >= 72 && border.ActualHeight >= 44 &&
                    border.Child is Panel or ContentPresenter or ContentControl &&
                    (border.Padding.Left >= 6 || border.Padding.Top >= 6)) fallback = border;
            }
            element = parent;
        }
        return fallback;
    }

    private static readonly string[] TileStyles = { "TileButton" };
    private static readonly string[] CardStyles = { "WorkspaceCard", "RoomCard", "ResourceFileCard" };

    private static void Attach(FrameworkElement card)
    {
        var layer = AdornerLayer.GetAdornerLayer(card);
        if (layer == null) return;
        _glow = new GlowAdorner(card);
        _layer = layer;
        _card = card;
        layer.Add(_glow);
        card.MouseLeave += OnLeave;
        card.Unloaded += OnUnloaded;
    }

    private static void OnLeave(object sender, MouseEventArgs e) => Detach();
    private static void OnUnloaded(object sender, RoutedEventArgs e) => Detach();

    private static void Detach()
    {
        if (_card != null)
        {
            _card.MouseLeave -= OnLeave;
            _card.Unloaded -= OnUnloaded;
        }
        if (_glow != null) _layer?.Remove(_glow);
        _card = null;
        _glow = null;
        _layer = null;
        _lastHit = null;
    }

    private sealed class GlowAdorner : Adorner
    {
        private readonly Brush _light;
        private readonly TranslateTransform _offset = new();
        internal GlowAdorner(FrameworkElement card) : base(card)
        {
            IsHitTestVisible = false;
            IsClipEnabled = true;
            Focusable = false;
            var color = (card.TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? SystemColors.HighlightColor;
            var soft = Color.FromArgb((byte)Math.Round(SurfaceAppearance.Current.LightStrength * .46), color.R, color.G, color.B);
            var clear = Color.FromArgb(0, color.R, color.G, color.B);
            _light = new RadialGradientBrush(soft, clear);
            _light.Freeze();
        }

        internal void Move(Point point)
        {
            _offset.X = point.X;
            _offset.Y = point.Y;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var card = (FrameworkElement)AdornedElement;
            if (card.RenderSize.Width <= 0 || card.RenderSize.Height <= 0) return;
            var r = card is Border border ? border.CornerRadius.TopLeft : 0;
            dc.PushClip(new RectangleGeometry(new Rect(card.RenderSize), r, r));
            dc.PushTransform(_offset);
            dc.DrawEllipse(_light, null, new Point(), 128, 98);
            dc.Pop();
            dc.Pop();
        }
    }
}
