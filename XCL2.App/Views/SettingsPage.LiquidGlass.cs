using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private static readonly Point RestingReflection = new(0.18, 0.04);
    private readonly VisualBrush _settingsBackdrop = CreateCachedBackdropBrush();
    private readonly BlurEffect _settingsBlur = new() { RenderingBias = RenderingBias.Performance };
    private readonly RectangleGeometry _settingsFrostClip = new() { RadiusX = 20, RadiusY = 20 };
    private bool _glassEventsAttached;
    private bool _glassSurfaceInitialized;
    private bool _settingsGlassVisible;
    private bool _glassPreviewActive;
    private bool _updatingGlassSurface;
    private double _settingsBlurRadius;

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
        GlassFrost.Effect = null;
        GlassFrostLayer.Clip = _settingsFrostClip;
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
        GlassSurface.IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) RestoreGlassPreview();
            UpdateGlassSurface();
        };
        GlassSurface.PreviewMouseMove += MoveGlassReflection;
        GlassSurface.MouseLeave += (_, _) => ResetGlassReflection();
        Loaded += (_, _) =>
        {
            if (_glassEventsAttached) return;
            _glassEventsAttached = true;
            SystemParameters.StaticPropertyChanged += GlassSystemSettingsChanged;
            SurfaceAppearance.Changed += GlassEffectsChanged;
            AnimationSettingsService.Changed += GlassEffectsChanged;
            _owner.ConfigService.Saved += GlassEffectsChanged;
            _owner.WallpaperMotionChanged += UpdateGlassBackdrop;
            _owner.CustomBackgroundSurface.SizeChanged += GlassBackdropSizeChanged;
            _owner.GlassThemeBackdrop.IsVisibleChanged += GlassBackdropVisibilityChanged;
            _owner.CustomBackgroundImageLayer.IsVisibleChanged += GlassBackdropVisibilityChanged;
            _owner.CustomBackgroundVideoLayer.IsVisibleChanged += GlassBackdropVisibilityChanged;
            UpdateGlassSurface();
        };
        Unloaded += (_, _) =>
        {
            _glassEventsAttached = false;
            _glassSurfaceInitialized = false;
            _settingsGlassVisible = false;
            SystemParameters.StaticPropertyChanged -= GlassSystemSettingsChanged;
            SurfaceAppearance.Changed -= GlassEffectsChanged;
            AnimationSettingsService.Changed -= GlassEffectsChanged;
            _owner.ConfigService.Saved -= GlassEffectsChanged;
            _owner.WallpaperMotionChanged -= UpdateGlassBackdrop;
            _owner.CustomBackgroundSurface.SizeChanged -= GlassBackdropSizeChanged;
            _owner.GlassThemeBackdrop.IsVisibleChanged -= GlassBackdropVisibilityChanged;
            _owner.CustomBackgroundImageLayer.IsVisibleChanged -= GlassBackdropVisibilityChanged;
            _owner.CustomBackgroundVideoLayer.IsVisibleChanged -= GlassBackdropVisibilityChanged;
            ResetGlassReflection();
            HideGlassBackdrop();
            RestoreGlassPreview();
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
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(SystemParameters.HighContrast)) GlassEffectsChanged();
    }

    private void GlassEffectsChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.BeginInvoke(new Action(GlassEffectsChanged));
            return;
        }
        // Global effect changes refresh availability without writing this page's
        // draft back over another source of appearance settings.
        if (_glassEventsAttached) UpdateGlassSurface(applyAppearance: false);
    }

    private void RestoreGlassPreview()
    {
        if (!_glassPreviewActive) return;
        _glassPreviewActive = false;
        SurfaceAppearance.Load(_owner.ConfigService.Config);
    }

    private void GlassBackdropSizeChanged(object sender, SizeChangedEventArgs e) => UpdateGlassBackdrop();
    private void GlassBackdropVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateGlassBackdrop();

    private void UpdateGlassSurface(bool applyAppearance = true)
    {
        if (_updatingGlassSurface) return;
        _updatingGlassSurface = true;
        try
        {
            var effectsAllowed = SurfaceAppearance.EffectsAllowed;
            var pointerAllowed = SurfaceAppearance.PointerAllowed;
            var enabled = SettingsGlassCheck.IsChecked == true && effectsAllowed;
            var pageGlass = PageGlassCheck.IsChecked == true;
            var dialogGlass = DialogGlassCheck.IsChecked == true;
            var pageLight = PageLightCheck.IsChecked == true;
            var cardLight = CardLightCheck.IsChecked == true;
            var liquid = LiquidOpticsCheck.IsChecked == true;
            var controlsEnabled = effectsAllowed && liquid || enabled || effectsAllowed && (pageGlass || dialogGlass);
            var blurEnabled = enabled || effectsAllowed && (pageGlass || dialogGlass);
            var pointerEnabled = pointerAllowed && (pageLight || cardLight);
            if (SettingsGlassControls.IsEnabled != controlsEnabled) SettingsGlassControls.IsEnabled = controlsEnabled;
            if (MaterialBlurSlider.IsEnabled != blurEnabled) MaterialBlurSlider.IsEnabled = blurEnabled;
            if (PointerStrengthSlider.IsEnabled != pointerEnabled) PointerStrengthSlider.IsEnabled = pointerEnabled;
            if (GlassLightSlider.IsEnabled != enabled) GlassLightSlider.IsEnabled = enabled;

            if (applyAppearance && IsLoaded && IsVisible)
            {
                var current = SurfaceAppearance.Current;
                var strength = (int)PointerStrengthSlider.Value;
                var blur = (int)MaterialBlurSlider.Value;
                var transparency = (int)GlassTransparencySlider.Value;
                var refraction = (int)GlassRefractionSlider.Value;
                _glassPreviewActive = true;
                if (current.PageGlass != pageGlass || current.DialogGlass != dialogGlass || current.PageLight != pageLight ||
                    current.CardLight != cardLight || current.LightStrength != strength || current.BlurRadius != blur ||
                    current.Transparency != transparency || current.Refraction != refraction || current.Liquid != liquid)
                    SurfaceAppearance.Apply(new SurfaceAppearance(pageGlass, dialogGlass, pageLight, cardLight,
                        strength, blur, transparency, refraction, liquid));
            }

            var visible = enabled && IsLoaded && IsVisible;
            var opacity = visible ? 1 - GlassTransparencySlider.Value / 100 : 1;
            var radius = MaterialBlurSlider.Value;
            var backdropChanged = !_glassSurfaceInitialized || _settingsGlassVisible != visible ||
                GlassBody.Opacity != opacity || _settingsBlurRadius != radius;
            _glassSurfaceInitialized = true;
            _settingsGlassVisible = visible;
            _settingsBlurRadius = radius;
            var corners = new CornerRadius(visible ? 20 : 10);
            if (GlassBody.CornerRadius != corners) GlassBody.CornerRadius = corners;
            if (GlassBody.Opacity != opacity) GlassBody.Opacity = opacity;
            var tint = visible ? 0.45 : 0;
            if (GlassTint.Opacity != tint) GlassTint.Opacity = tint;
            var tintVisibility = tint > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (GlassTint.Visibility != tintVisibility) GlassTint.Visibility = tintVisibility;
            var light = visible ? GlassLightSlider.Value / 100 : 0;
            if (GlassLightLayer.Opacity != light) GlassLightLayer.Opacity = light;
            var lightVisibility = light > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (GlassLightLayer.Visibility != lightVisibility) GlassLightLayer.Visibility = lightVisibility;
            if (!visible || light <= 0 || !pageLight || !pointerAllowed) ResetGlassReflection();
            if (backdropChanged) UpdateGlassBackdrop();
        }
        finally { _updatingGlassSurface = false; }
    }

    private void HideGlassBackdrop()
    {
        if (_settingsBackdrop.Visual != null) _settingsBackdrop.Visual = null;
        if (GlassFrost.Effect != null) GlassFrost.Effect = null;
        if (GlassFrostLayer.Visibility != Visibility.Collapsed) GlassFrostLayer.Visibility = Visibility.Collapsed;
    }

    private void UpdateGlassBackdrop()
    {
        // A fully opaque body hides the entire backdrop. Do not translate, sample,
        // blur or update a clip when transparency is 0%.
        if (!IsLoaded || !IsVisible || _owner.HasMovingWallpaper || !_settingsGlassVisible || GlassBody.Opacity >= 1 || !SurfaceAppearance.EffectsAllowed ||
            GlassSurface.ActualWidth <= 0 || GlassSurface.ActualHeight <= 0 || !_owner.IsAncestorOf(GlassSurface))
        {
            HideGlassBackdrop();
            return;
        }
        var hasWallpaper = _owner.CustomBackgroundImageLayer.IsVisible || _owner.CustomBackgroundVideoLayer.IsVisible || _owner.GlassThemeBackdrop.IsVisible;
        if (!hasWallpaper)
        {
            HideGlassBackdrop();
            return;
        }

        // Sample only the independent wallpaper visual. Overscan supplies pixels to the blur
        // kernel beyond the rounded edge; a slightly magnified second sample refracts the rim.
        var backdrop = _owner.CustomBackgroundSurface;
        var location = GlassSurface.TranslatePoint(new Point(), backdrop);
        var bounds = new Rect(location, GlassSurface.RenderSize);
        var frostBounds = bounds;
        frostBounds.Inflate(-GlassFrost.Margin.Left, -GlassFrost.Margin.Top);
        if (_settingsBackdrop.Viewbox != frostBounds) _settingsBackdrop.Viewbox = frostBounds;
        if (!ReferenceEquals(_settingsBackdrop.Visual, backdrop)) _settingsBackdrop.Visual = backdrop;
        var clipBounds = new Rect(GlassSurface.RenderSize);
        if (_settingsFrostClip.Rect != clipBounds) _settingsFrostClip.Rect = clipBounds;
        if (_settingsBlurRadius > 0 && _settingsBlur.Radius != _settingsBlurRadius) _settingsBlur.Radius = _settingsBlurRadius;
        Effect? effect = _settingsBlurRadius > 0 ? _settingsBlur : null;
        if (!ReferenceEquals(GlassFrost.Effect, effect)) GlassFrost.Effect = effect;
        if (GlassFrostLayer.Visibility != Visibility.Visible) GlassFrostLayer.Visibility = Visibility.Visible;
    }

    private void MoveGlassReflection(object sender, MouseEventArgs e)
    {
        if (!IsLoaded || !IsVisible || GlassLightLayer.Opacity <= 0 || !SurfaceAppearance.Current.PageLight || !SurfaceAppearance.PointerAllowed) return;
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
        if (_settingsReflection.Center != position) _settingsReflection.Center = position;
        if (_settingsReflection.GradientOrigin != position) _settingsReflection.GradientOrigin = position;
    }
}
