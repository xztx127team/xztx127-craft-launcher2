using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private Action? _endThemeReveal;
    private long _nextThemeSnapshotTick;

    internal void ApplyManualTheme(FrameworkElement button)
    {
        var interrupted = _endThemeReveal != null;
        _endThemeReveal?.Invoke();

        var size = RootWindowGrid.RenderSize;
        var strength = AnimationSettingsService.Intensity(AnimationKind.More);
        RenderTargetBitmap? previous = null;
        var center = new Point();
        var baseColor = ThemeService.CurrentIsDarkMode ? Colors.Black : Colors.White;
        var now = Environment.TickCount64;
        if (!interrupted && now >= _nextThemeSnapshotTick && strength > 0 && !SystemParameters.HighContrast && IsVisible &&
            button.IsVisible && RootWindowGrid.IsAncestorOf(button) && size.Width >= 1 && size.Height >= 1)
        {
            _nextThemeSnapshotTick = now + 300;
            center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), RootWindowGrid);
            if (TryFindResource("PanelBrush") is SolidColorBrush panel)
                baseColor = Color.FromRgb(panel.Color.R, panel.Color.G, panel.Color.B);
            // One snapshot of the old theme. Bound its native allocation even on a high-DPI 4K display.
            var scale = Math.Min(1, Math.Min(1400 / size.Width, 900 / size.Height));
            try
            {
                var frame = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale),
                    (int)Math.Ceiling(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                frame.Render(RootWindowGrid);
                frame.Freeze();
                previous = frame;
            }
            catch (Exception ex) when (ex is OutOfMemoryException or COMException or InvalidOperationException or ArgumentException)
            {
                // A renderer that cannot capture this surface can still switch palettes normally.
            }
        }

        var cfg = ConfigService.Config;
        ThemeService.ApplyForCurrentState(cfg.GuestModeEnabled, cfg.UiSkin, cfg.IsDarkMode, cfg.CustomAccentColor);
        if (previous == null) return;

        var dx = Math.Max(Math.Abs(center.X), Math.Abs(size.Width - center.X));
        var dy = Math.Max(Math.Abs(center.Y), Math.Abs(size.Height - center.Y));
        var radius = Math.Sqrt(dx * dx + dy * dy) + 2;
        var hole = new EllipseGeometry(center, radius, radius);
        var clip = new GeometryGroup { FillRule = FillRule.EvenOdd };
        clip.Children.Add(new RectangleGeometry(new Rect(size)));
        clip.Children.Add(hole);
        var image = new Image { Source = previous, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.LowQuality);
        var layer = new Border
        {
            Background = new SolidColorBrush(baseColor), Child = image, Clip = clip,
            IsHitTestVisible = false, Focusable = false, Opacity = .45 + .55 * strength
        };
        Grid.SetRowSpan(layer, RootWindowGrid.RowDefinitions.Count);
        Panel.SetZIndex(layer, int.MaxValue);
        RootWindowGrid.Children.Add(layer);

        var animation = new DoubleAnimation(0, radius, AnimationSettingsService.Duration(290, AnimationKind.More))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        var clock = animation.CreateClock();
        bool finished = false;
        void Finish()
        {
            if (finished) return;
            finished = true;
            _endThemeReveal = null;
            clock.Completed -= OnCompleted;
            AnimationSettingsService.Changed -= Finish;
            StateChanged -= OnCompleted;
            RootWindowGrid.SizeChanged -= OnSizeChanged;
            RootWindowGrid.IsVisibleChanged -= OnVisibilityChanged;
            RootWindowGrid.Unloaded -= OnUnloaded;
            RootWindowGrid.Children.Remove(layer);
            image.Source = null;
            hole.ApplyAnimationClock(EllipseGeometry.RadiusXProperty, null);
            hole.ApplyAnimationClock(EllipseGeometry.RadiusYProperty, null);
        }
        void OnCompleted(object? sender, EventArgs e) => Finish();
        void OnSizeChanged(object sender, SizeChangedEventArgs e) => Finish();
        void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) { if (!(bool)e.NewValue) Finish(); }
        void OnUnloaded(object sender, RoutedEventArgs e) => Finish();
        _endThemeReveal = Finish;
        clock.Completed += OnCompleted;
        StateChanged += OnCompleted;
        AnimationSettingsService.Changed += Finish;
        RootWindowGrid.SizeChanged += OnSizeChanged;
        RootWindowGrid.IsVisibleChanged += OnVisibilityChanged;
        RootWindowGrid.Unloaded += OnUnloaded;
        hole.ApplyAnimationClock(EllipseGeometry.RadiusXProperty, clock);
        hole.ApplyAnimationClock(EllipseGeometry.RadiusYProperty, clock);
    }
}
