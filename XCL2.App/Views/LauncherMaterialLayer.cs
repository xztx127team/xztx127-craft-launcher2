using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Draws a material behind the content using a separate visual as its source.</summary>
public sealed class LauncherMaterialLayer : Grid
{
    private readonly Border _sample = new() { ClipToBounds = true };
    private readonly VisualBrush _pixels = new() { AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute };
    private readonly BitmapCache _sampleCache = new(0.65);
    private readonly BlurEffect _blur = new() { RenderingBias = RenderingBias.Performance };
    private readonly LiquidGlassRim _rim = new();
    private MainWindow? _owner;
    private DispatcherOperation? _pendingSample;
    private SolidColorBrush? _pageBrush;
    // Live-resizing would re-render the refracting rim for every intermediate size; hold it until the size settles.
    private readonly DispatcherTimer _rimSettle = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(160) };
    private bool _rimHeld;
    public bool IsDialog { get; set; }

    public LauncherMaterialLayer()
    {
        IsHitTestVisible = false;
        Focusable = false;
        ClipToBounds = true;
        _sample.Background = _pixels;
        Children.Add(_sample);
        Children.Add(_rim);
        _rimSettle.Tick += (_, _) =>
        {
            _rimSettle.Stop();
            _rimHeld = false;
            ScheduleSample();
        };
        Loaded += (_, _) =>
        {
            if (_owner != null || Window.GetWindow(this) is not MainWindow window) return;
            _owner = window;
            SurfaceAppearance.Changed += Refresh;
            ThemeService.AppearanceChanged += Refresh;
            AnimationSettingsService.Changed += Refresh;
            window.NativePreviewStateChanged += Refresh;
            window.WallpaperMotionChanged += Refresh;
            SystemParameters.StaticPropertyChanged += SystemChanged;
            window.CustomBackgroundImageLayer.IsVisibleChanged += VisibilityChanged;
            window.CustomBackgroundVideoLayer.IsVisibleChanged += VisibilityChanged;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            if (_owner == null) return;
            SurfaceAppearance.Changed -= Refresh;
            ThemeService.AppearanceChanged -= Refresh;
            AnimationSettingsService.Changed -= Refresh;
            _owner.NativePreviewStateChanged -= Refresh;
            _owner.WallpaperMotionChanged -= Refresh;
            SystemParameters.StaticPropertyChanged -= SystemChanged;
            _owner.CustomBackgroundImageLayer.IsVisibleChanged -= VisibilityChanged;
            _owner.CustomBackgroundVideoLayer.IsVisibleChanged -= VisibilityChanged;
            SetSampling(false);
            RemovePageBrush();
            _rimSettle.Stop();
            _rimHeld = false;
            _owner = null;
        };
        IsVisibleChanged += VisibilityChanged;
    }

    private void SystemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) Refresh();
    }

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        if (_owner == null) return;
        var settings = SurfaceAppearance.Current;
        var allowed = IsVisible && SurfaceAppearance.EffectsAllowed;
        var frost = allowed && (IsDialog ? settings.DialogGlass : settings.PageGlass);
        var video = _owner.CustomBackgroundVideoLayer.IsVisible;
        var canSample = RenderCapability.Tier >= 0x10000 && !video && !_owner.HasMovingWallpaper &&
            !WindowsCompatibilityService.Current.IsEnabled;
        // A video wallpaper changes every frame, which would force the refracting rim to re-sample and
        // re-render continuously. Keep the frost, skip the per-frame refraction there.
        var liquid = allowed && settings.Liquid && settings.Refraction > 0 && canSample;
        var glass = frost || liquid;
        var activePage = !IsDialog && !_owner.IsNativePreviewOpen;
        bool hasWallpaper = _owner.CustomBackgroundImageLayer.IsVisible || _owner.CustomBackgroundVideoLayer.IsVisible;
        _owner.GlassThemeBackdrop.Visibility = !hasWallpaper && SurfaceAppearance.EffectsAllowed &&
            (settings.PageGlass || settings.DialogGlass || settings.Liquid || _owner.ConfigService.Config.SettingsLiquidGlassEnabled) ? Visibility.Visible : Visibility.Collapsed;
        bool hasBackdrop = hasWallpaper || _owner.GlassThemeBackdrop.IsVisible;
        var panel = (TryFindResource("PopupSurfaceBrush") as SolidColorBrush)?.Color ?? SystemColors.WindowColor;
        if (IsDialog)
        {
            // The existing popup sliders still control the tint and the blur when custom styling is active.
            var tint = _owner.OverlayCardBackgroundLayer;
            if (!glass)
            {
                Background = new SolidColorBrush(panel);
                tint.Opacity = 1;
            }
            else
            {
                Background = canSample ? null : new SolidColorBrush(panel);
                tint.Opacity = ThemeService.PopupCustomEnabled ? 1 :
                    ThemeService.ReadableMaterialOpacity(this, panel, 1 - settings.Transparency / (liquid ? 95d : 220d));
            }
        }
        else
        {
            if (activePage && glass)
            {
                // Use the actual wallpaper under a translucent page; reserve the gradient for an empty backdrop.
                if (hasBackdrop) Background = null;
                else
                {
                    var accent = (TryFindResource("GlowBrush") as SolidColorBrush)?.Color ?? panel;
                    var tone = Color.FromRgb((byte)(panel.R * .92 + accent.R * .08),
                        (byte)(panel.G * .92 + accent.G * .08), (byte)(panel.B * .92 + accent.B * .08));
                    var baseBrush = new LinearGradientBrush(tone, panel, 38);
                    baseBrush.Freeze();
                    Background = baseBrush;
                }
                var color = panel;
                color.A = hasWallpaper ? (byte)Math.Round(255 * ThemeService.WallpaperPanelOpacityPercent / 100d)
                    : (byte)Math.Round(255 * (1 - settings.Transparency / 145d));
                if (_pageBrush?.Color != color)
                {
                    _pageBrush = new SolidColorBrush(color);
                    _pageBrush.Freeze();
                    _owner.ContentViewport.Resources["PanelBrush"] = _pageBrush;
                }
            }
            else { RemovePageBrush(); Background = null; }
        }
        var radius = IsDialog && ThemeService.PopupCustomEnabled &&
            TryFindResource("PopupBlurEffect") is BlurEffect custom ? custom.Radius : settings.BlurRadius;
        if (!frost) radius = 0;
        _blur.Radius = radius;
        _sample.Effect = canSample && frost && radius > 0 ? _blur : null;
        _sample.CacheMode = canSample && frost && radius > 0 ? _sampleCache : null;
        _sample.Margin = new Thickness(-Math.Ceiling(radius * 1.5));
        _sample.Opacity = IsDialog ? 1 : 1 - ThemeService.ReadableMaterialOpacity(this, panel, 1 - settings.Transparency / 130d);
        if (!liquid) _rim.SetSource(null, Rect.Empty, 0);
        SetSampling(canSample && glass && (IsDialog || activePage && hasBackdrop));
    }

    private void SetSampling(bool enabled)
    {
        if (_owner == null) return;
        if (enabled && _pixels.Visual == null)
        {
            _pixels.Visual = _owner.CustomBackgroundSurface;
            _sample.Visibility = Visibility.Visible;
            _sample.SizeChanged += GeometryChanged;
            _owner.CustomBackgroundSurface.SizeChanged += GeometryChanged;
            _owner.AppBodyGrid.SizeChanged += GeometryChanged;
            _owner.PreviewCategoryBar.SizeChanged += GeometryChanged;
            _owner.SidebarAreaBorder.SizeChanged += GeometryChanged;
            _owner.UiZoomTransform.Changed += ZoomChanged;
        }
        else if (!enabled)
        {
            if (_pixels.Visual != null)
            {
                _sample.SizeChanged -= GeometryChanged;
                _owner.CustomBackgroundSurface.SizeChanged -= GeometryChanged;
                _owner.AppBodyGrid.SizeChanged -= GeometryChanged;
                _owner.PreviewCategoryBar.SizeChanged -= GeometryChanged;
                _owner.SidebarAreaBorder.SizeChanged -= GeometryChanged;
                _owner.UiZoomTransform.Changed -= ZoomChanged;
            }
            _pendingSample?.Abort();
            _pendingSample = null;
            _rimSettle.Stop();
            _rimHeld = false;
            _pixels.Visual = null;
            _sample.Visibility = Visibility.Collapsed;
            _rim.SetSource(null, Rect.Empty, 0);
            return;
        }
        ScheduleSample();
    }

    private void GeometryChanged(object sender, SizeChangedEventArgs e)
    {
        HoldRim();
        ScheduleSample();
    }

    private void ZoomChanged(object? sender, EventArgs e)
    {
        HoldRim();
        ScheduleSample();
    }

    private void HoldRim()
    {
        if (!SurfaceAppearance.Current.Liquid || _pixels.Visual == null) return;
        _rimHeld = true;
        _rim.Suspend();
        _rimSettle.Stop();
        _rimSettle.Start();
    }

    private void ScheduleSample()
    {
        if (_pendingSample == null && _pixels.Visual != null)
            _pendingSample = Dispatcher.InvokeAsync(UpdateSample, DispatcherPriority.Loaded);
    }

    private void UpdateSample()
    {
        _pendingSample = null;
        if (_pixels.Visual is not FrameworkElement source || !_sample.IsArrangeValid ||
            !source.IsArrangeValid || _sample.ActualWidth < 1 || _sample.ActualHeight < 1) return;
        var presentation = PresentationSource.FromVisual(_sample);
        if (presentation == null || !ReferenceEquals(presentation, PresentationSource.FromVisual(source))) return;
        // Transform both corners so launcher's UI zoom and DPI do not offset the sample.
        var bounds = _sample.TransformToVisual(source).TransformBounds(new Rect(_sample.RenderSize));
        if (!_rimHeld && SurfaceAppearance.Current.Liquid && RenderCapability.Tier >= 0x10000 && ActualWidth > 0 && ActualHeight > 0 &&
            !_owner!.CustomBackgroundVideoLayer.IsVisible)
            _rim.SetSource(source, TransformToVisual(source).TransformBounds(new Rect(RenderSize)), SurfaceAppearance.Current.Refraction, RenderSize);
        if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0 && _pixels.Viewbox != bounds) _pixels.Viewbox = bounds;
    }

    private void RemovePageBrush()
    {
        if (_pageBrush != null && _owner != null && ReferenceEquals(_owner.ContentViewport.Resources["PanelBrush"], _pageBrush))
            _owner.ContentViewport.Resources.Remove("PanelBrush");
        _pageBrush = null;
    }

}
