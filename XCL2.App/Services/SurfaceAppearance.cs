using System.Windows;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal sealed record SurfaceAppearance(bool PageGlass, bool DialogGlass, bool PageLight, bool CardLight,
    int LightStrength, int BlurRadius, int Transparency, int Refraction = 55, bool Liquid = false)
{
    internal static SurfaceAppearance Current { get; private set; } = new(false, false, true, true, 50, 12, 38);
    internal static event Action? Changed;
    private static bool _initialized;
    internal static void NotifyChanged() => Changed?.Invoke();
    internal static bool EffectsAllowed => !SystemParameters.HighContrast && !WindowsCompatibilityService.Current.IsEnabled && ConfigService.Active?.Config.LowPerformanceMode != true;
    internal static bool PointerAllowed => EffectsAllowed && AnimationSettingsService.IsEnabled(AnimationKind.ControlFeedback);

    internal static void Load(AppConfig config) => Apply(new SurfaceAppearance(config.PageGlassEnabled,
        config.DialogGlassEnabled, config.PagePointerLightEnabled, config.CardPointerLightEnabled,
        Math.Clamp(config.PointerLightStrengthPercent, 0, 100), Math.Clamp(config.MaterialBlurRadius, 0, 28),
        Math.Clamp(config.SettingsGlassTransparencyPercent, 0, 80), Math.Clamp(config.GlassRefractionPercent, 0, 100), config.RefractiveGlassEnabled));

    internal static void Apply(SurfaceAppearance appearance)
    {
        if (_initialized && Current == appearance) return;
        _initialized = true;
        Current = appearance;
        CardHoverGlow.Configure(appearance.CardLight && appearance.LightStrength > 0);
        Changed?.Invoke();
    }
}
