using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private static readonly Point RestingReflection = new(0.18, 0.04);
    private readonly VisualBrush _settingsBackdrop = CreateCachedBackdropBrush();

    private static VisualBrush CreateCachedBackdropBrush()
    {
        var brush = new VisualBrush { AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute };
        // Cache the rasterised wallpaper; it is only re-rendered when the source changes enough to matter.
        RenderOptions.SetCachingHint(brush, CachingHint.Cache);
        RenderOptions.SetCacheInvalidationThresholdMinimum(brush, 0.5);
        RenderOptions.SetCacheInvalidationThresholdMaximum(brush, 2.0);
        return brush;
    }

    private readonly RadialGradientBrush _settingsReflection = new()
    {
        Center = RestingReflection,
        GradientOrigin = RestingReflection,
        RadiusX = 0.68,
        RadiusY = 0.52,
        GradientStops =
        {
            new GradientStop(Color.FromArgb(85, 255, 255, 255), 0),
            new GradientStop(Color.FromArgb(26, 231, 250, 255), 0.45),
            new GradientStop(Color.FromArgb(0, 224, 248, 255), 1)
        }
    };

    private PointerFrame _reflectionFrame = null!;

    private void InitializeGlassSettings(AppConfig config)
    {
        _reflectionFrame = new PointerFrame(SetGlassReflection);
        GlassFrost.Background = _settingsBackdrop;
        LiquidOpticsCheck.IsChecked = config.RefractiveGlassEnabled;
        GlassRefractionSlider.Value = config.GlassRefractionPercent;
        GlassReflection.Background = _settingsReflection;
        SettingsGlassCheck.IsChecked = config.SettingsLiquidGlassEnabled;
        PageGlassCheck.IsChecked = config.PageGlassEnabled;
        DialogGlassCheck.IsChecked = config.DialogGlassEnabled;
        PageLightCheck.IsChecked = config.PagePointerLightEnabled;
        CardLightCheck.IsChecked = config.CardPointerLightEnabled;
        MaterialBlurSlider.Value = Math.Clamp(config.MaterialBlurRadius, 0, 28);
        PointerStrengthSlider.Value = Math.Clamp(config.PointerLightStrengthPercent, 0, 100);
        GlassTransparencySlider.Value = Math.Clamp(config.SettingsGlassTransparencyPercent, 0, 80);
        GlassLightSlider.Value = Math.Clamp(config.SettingsGlassLightPercent, 0, 100);
        SettingsGlassCheck.Checked += (_, _) => { if (ConfirmHeavyGlass(SettingsGlassCheck)) UpdateGlassSurface(); };
        SettingsGlassCheck.Unchecked += (_, _) => UpdateGlassSurface();
        LiquidOpticsCheck.Checked += (_, _) => { if (ConfirmHeavyGlass(LiquidOpticsCheck)) UpdateGlassSurface(); };
        LiquidOpticsCheck.Unchecked += (_, _) => UpdateGlassSurface();
        GlassTransparencySlider.ValueChanged += (_, _) => UpdateGlassSurface();
        GlassLightSlider.ValueChanged += (_, _) => UpdateGlassSurface();
        foreach (var toggle in new[] { PageGlassCheck, DialogGlassCheck, PageLightCheck, CardLightCheck })
        {
            toggle.Checked += (_, _) => UpdateGlassSurface();
            toggle.Unchecked += (_, _) => UpdateGlassSurface();
        }
        GlassRefractionSlider.ValueChanged += (_, _) => UpdateGlassSurface();
        MaterialBlurSlider.ValueChanged += (_, _) => UpdateGlassSurface();
        PointerStrengthSlider.ValueChanged += (_, _) => UpdateGlassSurface();
        GlassSurface.SizeChanged += GlassBackdropSizeChanged;
        GlassSurface.PreviewMouseMove += MoveGlassReflection;
        GlassSurface.MouseLeave += (_, _) => ResetGlassReflection();
        Loaded += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged += GlassSystemSettingsChanged;
            _owner.CustomBackgroundSurface.SizeChanged += GlassBackdropSizeChanged;
            _owner.GlassThemeBackdrop.IsVisibleChanged += GlassBackdropVisibilityChanged;
            _owner.CustomBackgroundImageLayer.IsVisibleChanged += GlassBackdropVisibilityChanged;
            _owner.CustomBackgroundVideoLayer.IsVisibleChanged += GlassBackdropVisibilityChanged;
            UpdateGlassSurface();
        };
        Unloaded += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= GlassSystemSettingsChanged;
            _owner.CustomBackgroundSurface.SizeChanged -= GlassBackdropSizeChanged;
            _owner.GlassThemeBackdrop.IsVisibleChanged -= GlassBackdropVisibilityChanged;
            _owner.CustomBackgroundImageLayer.IsVisibleChanged -= GlassBackdropVisibilityChanged;
            _owner.CustomBackgroundVideoLayer.IsVisibleChanged -= GlassBackdropVisibilityChanged;
            ResetGlassReflection();
            _settingsBackdrop.Visual = null;
            SurfaceAppearance.Load(_owner.ConfigService.Config);
        };
        UpdateGlassSurface();
    }

    /// <summary>
    /// Liquid glass samples the wallpaper through a blur and a 3D bevel every frame the page moves,
    /// so ask before it is switched on. Only a real user toggle (mouse or keyboard on the box) is
    /// questioned; settings loaded from disk or reset by code never prompt. Returns false when the
    /// user declines, after unchecking the box again.
    /// </summary>
    private bool ConfirmHeavyGlass(System.Windows.Controls.CheckBox box)
    {
        if (!IsLoaded || box.IsChecked != true || !(box.IsMouseOver || box.IsKeyboardFocused)) return true;
        bool accepted = MessageBoxDialog.ShowConfirm(
            Loc.T("Str_Settings_LiquidGlassPerfWarning", "液态玻璃性能消耗较大，确定继续吗？"),
            Loc.T("Str_Settings_LiquidGlassPerfTitle", "性能提示"));
        if (!accepted) box.IsChecked = false;
        return accepted;
    }

    private void GlassSystemSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) UpdateGlassSurface();
    }

    private void GlassBackdropSizeChanged(object sender, SizeChangedEventArgs e) => UpdateGlassBackdrop();
    private void GlassBackdropVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateGlassBackdrop();

    private void UpdateGlassSurface()
    {
        bool enabled = SettingsGlassCheck.IsChecked == true && SurfaceAppearance.EffectsAllowed;
        SettingsGlassControls.IsEnabled = SurfaceAppearance.EffectsAllowed && LiquidOpticsCheck.IsChecked == true || enabled || SurfaceAppearance.EffectsAllowed && (PageGlassCheck.IsChecked == true || DialogGlassCheck.IsChecked == true);
        MaterialBlurSlider.IsEnabled = enabled || SurfaceAppearance.EffectsAllowed && (PageGlassCheck.IsChecked == true || DialogGlassCheck.IsChecked == true);
        PointerStrengthSlider.IsEnabled = SurfaceAppearance.PointerAllowed && (PageLightCheck.IsChecked == true || CardLightCheck.IsChecked == true);
        GlassLightSlider.IsEnabled = enabled;
        SurfaceAppearance.Apply(new SurfaceAppearance(PageGlassCheck.IsChecked == true, DialogGlassCheck.IsChecked == true,
            PageLightCheck.IsChecked == true, CardLightCheck.IsChecked == true, (int)PointerStrengthSlider.Value,
            (int)MaterialBlurSlider.Value, (int)GlassTransparencySlider.Value, (int)GlassRefractionSlider.Value, LiquidOpticsCheck.IsChecked == true));
        GlassBody.CornerRadius = new CornerRadius(enabled ? 20 : 10);
        GlassBody.Opacity = enabled ? 1 - GlassTransparencySlider.Value / 100 : 1;
        GlassFrost.Effect = enabled && MaterialBlurSlider.Value > 0
            ? new System.Windows.Media.Effects.BlurEffect { Radius = MaterialBlurSlider.Value, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance } : null;
        GlassTint.Opacity = enabled ? 0.45 : 0;
        GlassLightLayer.Opacity = enabled ? GlassLightSlider.Value / 100 : 0;
        if (!enabled || PageLightCheck.IsChecked != true) ResetGlassReflection();
        UpdateGlassBackdrop();
    }

    private void UpdateGlassBackdrop()
    {
        bool hasWallpaper = _owner.CustomBackgroundImageLayer.IsVisible || _owner.CustomBackgroundVideoLayer.IsVisible || _owner.GlassThemeBackdrop.IsVisible;
        if (!IsLoaded || !hasWallpaper || SettingsGlassCheck.IsChecked != true || !SurfaceAppearance.EffectsAllowed ||
            GlassSurface.ActualWidth <= 0 || GlassSurface.ActualHeight <= 0 || !_owner.IsAncestorOf(GlassSurface))
        {
            _settingsBackdrop.Visual = null;
            GlassFrostLayer.Visibility = Visibility.Collapsed;
            return;
        }

        // Sample only the independent wallpaper visual. Overscan supplies pixels to the blur
        // kernel beyond the rounded edge; a slightly magnified second sample refracts the rim.
        var backdrop = _owner.CustomBackgroundSurface;
        var location = GlassSurface.TranslatePoint(new Point(), backdrop);
        var bounds = new Rect(location, GlassSurface.RenderSize);
        var frostBounds = bounds;
        frostBounds.Inflate(-GlassFrost.Margin.Left, -GlassFrost.Margin.Top);
        _settingsBackdrop.Viewbox = frostBounds;
        _settingsBackdrop.Visual = GlassBody.Opacity < 1 ? backdrop : null;
        GlassFrostLayer.Clip = new RectangleGeometry(new Rect(GlassSurface.RenderSize), 20, 20);
        GlassFrostLayer.Visibility = _settingsBackdrop.Visual != null ? Visibility.Visible : Visibility.Collapsed;

    }

    private void MoveGlassReflection(object sender, MouseEventArgs e)
    {
        if (GlassLightLayer.Opacity <= 0 || !SurfaceAppearance.Current.PageLight || !SurfaceAppearance.PointerAllowed) return;
        if (GlassSurface.ActualWidth < 1 || GlassSurface.ActualHeight < 1) return;

        var point = e.GetPosition(GlassSurface);
        _reflectionFrame.Move(new Point(0.12 + 0.55 * point.X / GlassSurface.ActualWidth,
                                     0.04 + 0.42 * point.Y / GlassSurface.ActualHeight));
    }

    private void ResetGlassReflection()
    {
        _reflectionFrame.Cancel();
        SetGlassReflection(RestingReflection);
    }

    private void SetGlassReflection(Point position)
    {
        _settingsReflection.Center = position;
        _settingsReflection.GradientOrigin = position;
    }
}
