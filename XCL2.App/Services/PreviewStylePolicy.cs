using XCL2.App.Models;

namespace XCL2.App.Services;

internal static class PreviewStylePolicy
{
    internal static PreviewStylePreferences Normalize(PreviewStylePreferences? value)
    {
        var result = value?.Copy() ?? new();
        if (!Enum.IsDefined(result.Brand)) result.Brand = PreviewBrandStyle.Ordinary;
        result.CardCornerRadius = Math.Clamp(result.CardCornerRadius, 0, 32);
        if (!Enum.IsDefined(result.CardElevation)) result.CardElevation = PreviewCardElevation.Soft;
        if (!Enum.IsDefined(result.PageTransition)) result.PageTransition = PreviewPageTransition.FollowStyle;
        result.PageTransitionSpeedPercent = Math.Clamp(result.PageTransitionSpeedPercent, 50, 200);
        result.PageTransitionDistancePercent = Math.Clamp(result.PageTransitionDistancePercent, 0, 175);
        result.SurfaceOpacityPercent = Math.Clamp(result.SurfaceOpacityPercent, 20, 100);
        return result;
    }

    internal static PreviewStylePreferences Preset(PreviewBrandStyle brand) => Normalize(new()
    {
        Brand = brand,
        RoundedCards = true,
        Glass = brand == PreviewBrandStyle.Apple,
        DynamicIsland = brand == PreviewBrandStyle.Apple,
        SurfaceOpacityPercent = brand == PreviewBrandStyle.Apple ? 80 : 100
    });

    internal static bool Equivalent(PreviewStylePreferences? left, PreviewStylePreferences? right)
    {
        var a = Normalize(left); var b = Normalize(right);
        return (a.Brand, a.RoundedCards, a.Glass, a.Waterdrop, a.DynamicIsland, a.AnimateExpansion, a.ShowPraise, a.ShowTeasing, a.SurfaceOpacityPercent, a.PageTransition, a.PageTransitionSpeedPercent, a.PageTransitionDistancePercent, a.CardCornerRadius, a.CardElevation)
            == (b.Brand, b.RoundedCards, b.Glass, b.Waterdrop, b.DynamicIsland, b.AnimateExpansion, b.ShowPraise, b.ShowTeasing, b.SurfaceOpacityPercent, b.PageTransition, b.PageTransitionSpeedPercent, b.PageTransitionDistancePercent, b.CardCornerRadius, b.CardElevation);
    }

    internal static bool MaterialEffectsAllowed(bool lowPerformance, bool compatibility, bool highContrast)
        => !lowPerformance && !compatibility && !highContrast;

    internal static int EffectiveOpacity(PreviewStylePreferences? value, bool highContrast)
    {
        var p = Normalize(value);
        return p.Glass && !highContrast ? p.SurfaceOpacityPercent : 100;
    }

    internal static PreviewMaterialPalette Palette(PreviewBrandStyle brand, bool dark)
    {
        if (dark)
        {
            var surface = brand switch { PreviewBrandStyle.Apple => 0x262A32u, PreviewBrandStyle.Microsoft => 0x252B33u, _ => 0x242B35u };
            var accent = brand switch { PreviewBrandStyle.Apple => 0xA8C7FFu, _ => 0x98C9FFu };
            return new(0x141B25, surface, surface, 0xF6F8FC, 0xD7E0ED, 0x73849B,
                0x354359, 0x354F6C, accent, 0xB8D7FF, 0x15253B, 0x2A313E, 0xA5B2C5);
        }
        var card = brand switch { PreviewBrandStyle.Apple => 0xF9FAFDu, PreviewBrandStyle.Microsoft => 0xF8FAFCu, _ => 0xF9FBFDu };
        var color = brand switch { PreviewBrandStyle.Apple => 0x005AC4u, PreviewBrandStyle.Microsoft => 0x005FB8u, _ => 0x245B84u };
        return new(0xEAF0F7, 0xFFFFFF, card, 0x122034, 0x344157, 0x8290A4,
            0xE6EFFA, 0xD9E9FB, color, color, 0xFFFFFF, 0xE8EDF3, 0x59677A);
    }

    internal static uint Composite(uint foreground, uint background, double alpha)
    {
        alpha = Math.Clamp(double.IsFinite(alpha) ? alpha : 1, 0, 1);
        uint Channel(int shift) => (uint)Math.Round(((foreground >> shift) & 255) * alpha + ((background >> shift) & 255) * (1 - alpha));
        return (Channel(16) << 16) | (Channel(8) << 8) | Channel(0);
    }
    internal static double Contrast(uint first, uint second)
    {
        static double Luminance(uint color)
        {
            static double Linear(uint value) { var x = value / 255d; return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4); }
            return .2126 * Linear((color >> 16) & 255) + .7152 * Linear((color >> 8) & 255) + .0722 * Linear(color & 255);
        }
        var a = Luminance(first); var b = Luminance(second);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    // Short compositor-friendly travel keeps text readable during navigation. All
    // three preview styles share the same interruptible animation implementation.
    internal static PreviewEntranceMotion PageMotion(PreviewBrandStyle brand) => brand switch
    {
        PreviewBrandStyle.Microsoft => new(220, 16, 8, .55),
        PreviewBrandStyle.Apple => new(240, 14, 8, .65),
        _ => new(280, 18, 12, .35)
    };

    internal static PreviewEntranceMotion PageMotion(PreviewStylePreferences? preferences)
    {
        var p = Normalize(preferences);
        var preset = PageMotion(p.Brand);
        if (p.PageTransition == PreviewPageTransition.None) return new(0, 0, 0, 1);
        var milliseconds = (int)Math.Round(preset.Milliseconds * 100d / p.PageTransitionSpeedPercent);
        var distance = p.PageTransitionDistancePercent / 100d;
        return p.PageTransition switch
        {
            PreviewPageTransition.Fade => new(milliseconds, 0, 0, .28),
            PreviewPageTransition.Slide => new(milliseconds, 36 * distance, 0, .58),
            PreviewPageTransition.Rise => new(milliseconds, 0, 26 * distance, .55),
            _ => new(milliseconds, preset.HorizontalDistance * distance, preset.VerticalDistance * distance, preset.InitialOpacity)
        };
    }

    internal static double CardRadius(PreviewStylePreferences preferences)
    {
        if (!preferences.RoundedCards) return 2;
        if (preferences.CardCornerRadius > 0) return Math.Min(32, preferences.CardCornerRadius);
        return PresetRadius(preferences.Brand);
    }

    internal static int PresetRadius(PreviewBrandStyle brand) => brand switch
    {
        PreviewBrandStyle.Apple => 24, PreviewBrandStyle.Microsoft => 12, _ => 14
    };
}

/// <summary>Opaque text/control colors; alpha is applied only to the separate card material.</summary>
internal sealed record PreviewMaterialPalette(uint Page, uint Surface, uint Card, uint Primary, uint Secondary,
    uint Border, uint Hover, uint Selected, uint Accent, uint Action, uint ActionText, uint Disabled, uint DisabledText);

internal readonly record struct PreviewEntranceMotion(int Milliseconds, double HorizontalDistance, double VerticalDistance, double InitialOpacity);
