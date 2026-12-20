using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Animation;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Two bounded light sprites. Pointer input moves cached pixels inside fixed clips.</summary>
public sealed class LauncherPointerLight : Grid
{
    private readonly TranslateTransform _offset = new();
    private readonly Canvas _surface = new(), _rim = new();
    private readonly PointerFrame _frame;
    private FrameworkElement? _region;
    private MainWindow? _owner;
    private bool _tracking;
    public bool IsDialog { get; set; }

    public LauncherPointerLight()
    {
        IsHitTestVisible = false;
        Focusable = false;
        Opacity = 0;
        _frame = new PointerFrame(Position);
        Children.Add(_surface);
        Children.Add(_rim);
        SizeChanged += (_, _) => UpdateBounds();
        Loaded += (_, _) =>
        {
            if (_region != null || Window.GetWindow(this) is not MainWindow owner) return;
            _owner = owner;
            _region = IsDialog ? owner.OverlayCard : owner.ContentAreaBorder;
            SurfaceAppearance.Changed += Refresh;
            AnimationSettingsService.Changed += Refresh;
            ThemeService.AppearanceChanged += Refresh;
            owner.NativePreviewStateChanged += Refresh;
            SystemParameters.StaticPropertyChanged += SystemChanged;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            SurfaceAppearance.Changed -= Refresh;
            AnimationSettingsService.Changed -= Refresh;
            ThemeService.AppearanceChanged -= Refresh;
            if (_owner != null) _owner.NativePreviewStateChanged -= Refresh;
            SystemParameters.StaticPropertyChanged -= SystemChanged;
            Track(false);
            _owner = null;
            _region = null;
        };
        IsVisibleChanged += (_, _) => Refresh();
    }

    private void SystemChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SystemParameters.HighContrast)) Dispatcher.InvokeAsync(Refresh);
    }

    private void UpdateBounds()
    {
        var outer = new RectangleGeometry(new Rect(RenderSize), 7, 7);
        var inner = new Rect(RenderSize);
        inner.Inflate(-1.5, -1.5);
        _surface.Clip = outer;
        _rim.Clip = inner.IsEmpty ? outer : new CombinedGeometry(GeometryCombineMode.Exclude, outer, new RectangleGeometry(inner, 5.5, 5.5));
    }

    private void Refresh()
    {
        if (_region == null) return;
        var settings = SurfaceAppearance.Current;
        Track(IsVisible && settings.PageLight && SurfaceAppearance.PointerAllowed && settings.LightStrength > 0);
        _surface.Children.Clear();
        _rim.Children.Clear();
        if (!_tracking) return;
        var color = (TryFindResource("GlowBrush") as SolidColorBrush)?.Color ?? SystemColors.HighlightColor;
        AddSprite(_surface, IsDialog ? 340 : 520, IsDialog ? .26 : .20);
        AddSprite(_rim, 480, 1.4);
        if (_region.IsMouseOver) _frame.Move(Mouse.GetPosition(this));

        void AddSprite(Canvas layer, double diameter, double strength)
        {
            var lit = Color.FromArgb((byte)Math.Round(settings.LightStrength * strength), color.R, color.G, color.B);
            var brush = new RadialGradientBrush();
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(lit.A, (byte)((lit.R + 255) / 2),
                (byte)((lit.G + 255) / 2), (byte)((lit.B + 255) / 2)), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(lit.A * .58), lit.R, lit.G, lit.B), .36));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1));
            brush.Freeze();
            var sprite = new Ellipse
            {
                Width = diameter, Height = diameter * .8, Fill = brush,
                RenderTransform = _offset, CacheMode = new BitmapCache()
            };
            Canvas.SetLeft(sprite, -sprite.Width / 2);
            Canvas.SetTop(sprite, -sprite.Height / 2);
            layer.Children.Add(sprite);
        }
    }

    private void Track(bool enabled)
    {
        if (_region == null || _tracking == enabled) return;
        _tracking = enabled;
        if (enabled)
        {
            _region.PreviewMouseMove += Move;
            _region.MouseLeave += Leave;
        }
        else
        {
            _region.PreviewMouseMove -= Move;
            _region.MouseLeave -= Leave;
            HideLight();
        }
    }

    private void Move(object sender, MouseEventArgs e) => _frame.Move(e.GetPosition(this));
    private void Leave(object sender, MouseEventArgs e) => HideLight();

    private void HideLight()
    {
        _frame.Cancel();
        FadeTo(0);
    }

    private bool _lit;
    private void FadeTo(double level)
    {
        _lit = level > 0;
        var previous = Opacity;
        var time = AnimationSettingsService.Duration(_lit ? 120 : 220, AnimationKind.ControlFeedback);
        BeginAnimation(OpacityProperty, null);
        Opacity = level;
        if (_tracking && time > TimeSpan.Zero)
            BeginAnimation(OpacityProperty, new DoubleAnimation(previous, level, time)
                { FillBehavior = FillBehavior.Stop, EasingFunction = new QuadraticEase() });
    }

    private void Position(Point point)
    {
        _offset.X = point.X;
        _offset.Y = point.Y;
        if (!_lit) FadeTo(1);
    }
}
