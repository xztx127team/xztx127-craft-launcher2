using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Restorable resources for a preview scope, with matching fallback tokens for detached popups.</summary>
internal sealed class PreviewStyleResources
{
    private sealed record SavedValue(bool Existed, object? Original, object Applied);
    private readonly Dictionary<(ResourceDictionary Resources, object Key), SavedValue> _saved = new();

    internal void Apply(FrameworkElement root, PreviewStylePreferences? configured, bool enabled, bool lowPerformance,
        bool publishFallbacks = true)
    {
        root.Dispatcher.VerifyAccess();
        Restore();
        if (!enabled) return;
        var p = PreviewStylePolicy.Normalize(configured);
        var palette = PreviewStylePolicy.Palette(p.Brand, ThemeService.CurrentIsDarkMode);
        bool highContrast = SystemParameters.HighContrast;
        bool effects = PreviewStylePolicy.MaterialEffectsAllowed(lowPerformance, WindowsCompatibilityService.Current.IsEnabled, highContrast);
        int opacity = PreviewStylePolicy.EffectiveOpacity(p, highContrast);
        var readable=ThemeReadabilityPolicy.Resolve(new Dictionary<string,uint>
        {
            ["PanelBrush"]=palette.Card,["SideBrush"]=palette.Surface,["TextPrimaryBrush"]=palette.Primary,["TextSecondaryBrush"]=palette.Secondary,
            ["AccentBrush"]=palette.Accent,["AccentHoverBrush"]=palette.Accent,["GlowSoftBrush"]=palette.Hover,["BorderBrush2"]=palette.Border,
            ["ButtonBackgroundBrush"]=palette.Action,["ButtonHoverBackgroundBrush"]=PreviewStylePolicy.Composite(palette.Action,ThemeService.CurrentIsDarkMode?0xFFFFFFu:0u,.92),["ButtonForegroundBrush"]=palette.ActionText,
            ["SuccessTextBrush"]=AppRgb("SuccessTextBrush",palette.Primary),["WarningTextBrush"]=AppRgb("WarningTextBrush",palette.Primary),["WarningBannerBrush"]=AppRgb("WarningBannerBrush",palette.Card),["DangerBrush"]=AppRgb("DangerBrush",palette.Primary)
        }, ThemeService.CurrentIsDarkMode);
        var highlight=PreviewStylePolicy.Composite(palette.Card,0xFFFFFF,ThemeService.CurrentIsDarkMode ? .94 : .55);
        // Keep the chosen card alpha. Protect standalone labels with a local backing when
        // the same text would be illegible against a bright or dark frame of the wallpaper.
        int labelOpacity = ThemeReadabilityPolicy.SafeSurfaceOpacity(new[] { palette.Card },
            new[] { readable["TextPrimaryBrush"], readable["TextSecondaryBrush"] }, 0);
        Brush labelBacking = !highContrast && Math.Min(opacity, ThemeService.WallpaperPanelOpacityPercent) < labelOpacity
            ? Solid(palette.Card, labelOpacity) : Brushes.Transparent;
        Brush surface = Solid(palette.Surface);
        Brush card = Solid(palette.Card, opacity);
        if (p.Waterdrop && effects)
        {
            // Subtle lighting on the material only; text and interaction surfaces stay crisp.
            var cool = PreviewStylePolicy.Composite(palette.Card, palette.Accent, ThemeService.CurrentIsDarkMode ? .935 : .957);
            card = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color(highlight, opacity), 0), new(Color(palette.Card, opacity), .29),
                new(Color(palette.Card, opacity), .62), new(Color(cool, opacity), 1)
            }, new Point(.08, 0), new Point(.87, 1));
            card.Freeze();
        }
        double radius = PreviewStylePolicy.CardRadius(p);
        var elevation = effects ? p.CardElevation : PreviewCardElevation.Flat;
        bool raised = elevation == PreviewCardElevation.Raised;
        var shadow = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = elevation == PreviewCardElevation.Flat ? 0 : raised ? 24 : 13,
            ShadowDepth = elevation == PreviewCardElevation.Flat ? 0 : raised ? 4 : 2,
            Opacity = elevation switch
            {
                PreviewCardElevation.Raised => ThemeService.CurrentIsDarkMode ? .29 : .16,
                PreviewCardElevation.Soft => ThemeService.CurrentIsDarkMode ? .16 : .07,
                _ => 0
            }
        };
        // Preview surfaces share this immutable effect across cards.
        shadow.Freeze();
        var tokens = new Dictionary<string, object>
        {
            ["PreviewLabelBackdropBrush"] = labelBacking,
            ["PreviewExpansionEnabled"] = p.AnimateExpansion,
            ["PreviewCardRadius"] = new CornerRadius(radius),
            ["PreviewControlRadius"] = new CornerRadius(p.RoundedCards ? Math.Min(10, radius) : 2),
            ["PreviewCardClipRadius"] = radius,
            ["PreviewControlClipRadius"] = p.RoundedCards ? Math.Min(10, radius) : 2d,
            ["PreviewSurfaceBrush"] = highContrast ? SystemColors.WindowBrush : surface,
            ["PreviewCardBrush"] = highContrast ? SystemColors.WindowBrush : card,
            ["PreviewPrimaryTextBrush"] = highContrast ? SystemColors.WindowTextBrush : Solid(readable["TextPrimaryBrush"]),
            ["PreviewSecondaryTextBrush"] = highContrast ? SystemColors.WindowTextBrush : Solid(readable["TextSecondaryBrush"]),
            ["PreviewCardBorderBrush"] = highContrast ? SystemColors.WindowTextBrush : Solid(palette.Border),
            ["PreviewFocusBrush"] = highContrast ? SystemColors.HighlightBrush : Solid(readable["InputFocusBrush"]),
            ["PreviewHoverBrush"] = highContrast ? SystemColors.WindowBrush : Solid(readable["HoverBackgroundBrush"]),
            ["PreviewSelectedBrush"] = highContrast ? SystemColors.HighlightBrush : Solid(readable["SelectionBackgroundBrush"]),
            ["PreviewSelectedTextBrush"] = highContrast ? SystemColors.HighlightTextBrush : Solid(readable["SelectionForegroundBrush"]),
            ["PreviewActionBrush"] = highContrast ? SystemColors.HighlightBrush : Solid(readable["ButtonBackgroundBrush"]),
            ["PreviewActionHoverBrush"] = highContrast ? SystemColors.HighlightBrush : Solid(readable["ButtonHoverBackgroundBrush"]),
            ["PreviewActionTextBrush"] = highContrast ? SystemColors.HighlightTextBrush : Solid(readable["ButtonForegroundBrush"]),
            ["PreviewDisabledBrush"] = highContrast ? SystemColors.WindowBrush : Solid(readable["DisabledBackgroundBrush"]),
            ["PreviewDisabledTextBrush"] = highContrast ? SystemColors.WindowTextBrush : Solid(readable["DisabledForegroundBrush"]),
            ["PreviewIslandBrush"] = highContrast ? SystemColors.WindowBrush : Brushes.Black,
            ["PreviewIslandTextBrush"] = highContrast ? SystemColors.WindowTextBrush : Brushes.White,
            ["PreviewCardShadow"] = shadow
        };
        foreach (var (key, value) in tokens)
        {
            Put(root.Resources, key, value);
            // The Fluent dictionary also styles native secondary windows and context-menu HWNDs.
            // Publish only preview-owned token names, never overwrite the application's chosen theme.
            if (publishFallbacks && PreviewFluentTheme.IsEnabled && Application.Current is { } app && !ReferenceEquals(app.Resources, root.Resources))
                Put(app.Resources, key, value);
        }
        foreach(var(key,rgb) in readable)Put(root.Resources,key,Solid(rgb));
        if(highContrast)
        {
            foreach(var key in new[]{"InputBackgroundBrush","PopupSurfaceBrush","HoverBackgroundBrush","DisabledBackgroundBrush","WarningBannerBrush"})Put(root.Resources,key,SystemColors.WindowBrush);
            foreach(var key in new[]{"PopupForegroundBrush","InputForegroundBrush","InputPlaceholderBrush","HoverForegroundBrush","DisabledForegroundBrush","SuccessTextBrush","WarningTextBrush","DangerBrush","DangerHoverBrush","InputBorderBrush"})Put(root.Resources,key,SystemColors.WindowTextBrush);
            foreach(var key in new[]{"InputFocusBrush","SelectionBackgroundBrush","AccentBrush","AccentHoverBrush"})Put(root.Resources,key,SystemColors.HighlightBrush);
            foreach(var key in new[]{"SelectionForegroundBrush","AccentTextBrush"})Put(root.Resources,key,SystemColors.HighlightTextBrush);
            Put(root.Resources,"DangerForegroundBrush",SystemColors.WindowBrush);
        }
        // Legacy page-local layouts share the same readable material palette as new controls.
        Put(root.Resources, "PanelBrush", tokens["PreviewCardBrush"]);
        Put(root.Resources, "SideBrush", tokens["PreviewSurfaceBrush"]);
        Put(root.Resources, "PreviewHeaderBrush", tokens["PreviewCardBrush"]);
        Put(root.Resources, "TextPrimaryBrush", tokens["PreviewPrimaryTextBrush"]);
        Put(root.Resources, "TextSecondaryBrush", tokens["PreviewSecondaryTextBrush"]);
        Put(root.Resources, "PopupTextPrimaryBrush", tokens["PreviewPrimaryTextBrush"]);
        Put(root.Resources, "DrawerTextPrimaryBrush", tokens["PreviewPrimaryTextBrush"]);
        Put(root.Resources, "PopupPanelBrush", tokens["PreviewSurfaceBrush"]);
        Put(root.Resources, "DrawerBackgroundBrush", tokens["PreviewSurfaceBrush"]);
        Put(root.Resources, "PopupBlurEffect", new BlurEffect { Radius = effects && p.Glass ? 3 : 0 });
        Put(root.Resources, "DrawerBlurEffect", new BlurEffect { Radius = effects && p.Glass ? 3 : 0 });
        if (highContrast)
        {
            // All existing page labels use these legacy resource names. Respect the OS palette too.
            foreach (var key in new[] { "PanelBrush", "SideBrush", "PreviewPageBrush", "PreviewHeaderBrush" }) Put(root.Resources, key, SystemColors.WindowBrush);
            foreach (var key in new[] { "TextPrimaryBrush", "TextSecondaryBrush", "PopupTextPrimaryBrush", "DrawerTextPrimaryBrush" }) Put(root.Resources, key, SystemColors.WindowTextBrush);
            foreach (var key in new[] { "BorderBrush2", "DividerBrush", "BorderHoverBrush" }) Put(root.Resources, key, SystemColors.WindowTextBrush);
            Put(root.Resources, "AccentBrush", SystemColors.HighlightBrush);
            Put(root.Resources, "ButtonBackgroundBrush", SystemColors.HighlightBrush);
            Put(root.Resources, "ButtonHoverBackgroundBrush", SystemColors.HighlightBrush);
            Put(root.Resources, "ButtonForegroundBrush", SystemColors.HighlightTextBrush);
            Put(root.Resources, "GlowSoftBrush", SystemColors.WindowBrush);
            Put(root.Resources, "SoftHeaderBrush", SystemColors.HighlightBrush);
            Put(root.Resources, "SoftHeaderForegroundBrush", SystemColors.HighlightTextBrush);
        }
        if(publishFallbacks&&PreviewFluentTheme.IsEnabled)ThemeService.RefreshReadableGlobalOpacity();
    }

    private static uint AppRgb(string key,uint fallback)
    {
        if(Application.Current?.Resources[key] is not SolidColorBrush brush)return fallback;
        return (uint)(brush.Color.R<<16|brush.Color.G<<8|brush.Color.B);
    }
    private static Color Color(uint rgb, int opacity = 100) => System.Windows.Media.Color.FromArgb((byte)Math.Round(opacity * 2.55), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private static SolidColorBrush Solid(uint rgb, int opacity = 100)
    {
        var brush = new SolidColorBrush(Color(rgb, opacity)); brush.Freeze(); return brush;
    }
    private void Put(ResourceDictionary resources, object key, object value)
    {
        bool exists = resources.Keys.Cast<object>().Contains(key);
        var address = (resources, key);
        _saved[address] = _saved.TryGetValue(address, out var prior)
            ? prior with { Applied = value }
            : new(exists, exists ? resources[key] : null, value);
        resources[key] = value;
    }
    internal void Restore()
    {
        foreach (var ((resources, key), saved) in _saved)
        {
            if (!resources.Keys.Cast<object>().Contains(key) || !ReferenceEquals(resources[key], saved.Applied)) continue;
            if (saved.Existed) resources[key] = saved.Original;
            else resources.Remove(key);
        }
        _saved.Clear();
    }
}
