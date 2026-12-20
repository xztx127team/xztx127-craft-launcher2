using System.Windows;
using System.Windows.Media;

namespace XCL2.App.Services;

public static partial class ThemeService
{
    private static int _requestedGlobalOpacityPercent=80;
    private static readonly string[] ReadabilitySeedKeys={ "PanelBrush","SideBrush","TextPrimaryBrush","TextSecondaryBrush","AccentBrush","AccentHoverBrush","GlowSoftBrush","BorderBrush2","ButtonBackgroundBrush","ButtonHoverBackgroundBrush","ButtonForegroundBrush","SuccessTextBrush","WarningTextBrush","WarningBannerBrush","DangerBrush" };
    private static uint Rgb(Color c)=>(uint)(c.R<<16|c.G<<8|c.B);
    private static Color ReadColor(ResourceDictionary resources,string key)
        => resources[key] is SolidColorBrush brush?brush.Color:throw new InvalidOperationException("主题缺少纯色资源："+key);
    private static void PutColor(ResourceDictionary resources,string key,uint rgb,byte alpha=255)
    {
        var color=Color.FromArgb(alpha,(byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
        if(resources[key] is SolidColorBrush { IsFrozen:false } brush)brush.Color=color;
        else resources[key]=new SolidColorBrush(color);
    }
    private static void RefreshReadableResources()
    {
        if(Application.Current?.Resources is not { } resources)return;
        var seed=ReadabilitySeedKeys.ToDictionary(key=>key,key=>Rgb(ReadColor(resources,key)),StringComparer.Ordinal);
        foreach(var(key,value)in ThemeReadabilityPolicy.Resolve(seed, CurrentIsDarkMode))PutColor(resources,key,value);
        // Native templates (including TextEditor's internal menu subclasses and detached Popup HWNDs)
        // ask for system resource keys. Publish both sides together for each state.
        void Map(string name, params ResourceKey[] keys)
        {
            foreach (var key in keys)
                if (SystemParameters.HighContrast) resources.Remove(key);
                else resources[key] = resources[name];
        }
        Map("PopupSurfaceBrush", SystemColors.MenuBrushKey, SystemColors.MenuBarBrushKey, SystemColors.InfoBrushKey, SystemColors.WindowBrushKey);
        Map("PopupForegroundBrush", SystemColors.MenuTextBrushKey, SystemColors.InfoTextBrushKey, SystemColors.WindowTextBrushKey, SystemColors.ControlTextBrushKey);
        Map("InputBackgroundBrush", SystemColors.ControlBrushKey);
        Map("DisabledForegroundBrush", SystemColors.GrayTextBrushKey);
        Map("SelectionForegroundBrush", SystemColors.HighlightTextBrushKey, SystemColors.InactiveSelectionHighlightTextBrushKey);
        Map("SelectionBackgroundBrush", SystemColors.HighlightBrushKey, SystemColors.InactiveSelectionHighlightBrushKey, SystemColors.MenuHighlightBrushKey);
        if(!SystemParameters.HighContrast)return;
        void Group(Brush brush,params string[] keys) { foreach(var key in keys)resources[key]=brush; }
        Group(SystemColors.WindowBrush,"PanelBrush","SideBrush","PopupSurfaceBrush","InputBackgroundBrush","DisabledBackgroundBrush","HoverBackgroundBrush","GlowSoftBrush","WarningBannerBrush");
        Group(SystemColors.WindowTextBrush,"PopupForegroundBrush","CaptionArrowBrush","TextPrimaryBrush","TextSecondaryBrush","InputForegroundBrush","InputPlaceholderBrush","HoverForegroundBrush","DisabledForegroundBrush","SuccessTextBrush","WarningTextBrush","DangerBrush","BorderBrush2","InputBorderBrush","DividerBrush");
        Group(SystemColors.HighlightBrush,"AccentBrush","AccentHoverBrush","InputFocusBrush","SelectionBackgroundBrush","ButtonBackgroundBrush","ButtonHoverBackgroundBrush","SoftHeaderBrush");
        Group(SystemColors.HighlightTextBrush,"AccentTextBrush","SelectionForegroundBrush","ButtonForegroundBrush","SoftHeaderForegroundBrush");
        Group(SystemColors.WindowBrush,"DangerForegroundBrush");Group(SystemColors.WindowTextBrush,"DangerHoverBrush");
    }
    private static uint[] BackgroundCandidates(ResourceDictionary resources,params string[] names)
        => names.SelectMany(name=>
        {
            var color=ReadColor(resources,name);return new[]{0u,0xFFFFFFu}.Select(under=>ThemeReadabilityPolicy.Composite(Rgb(color),under,color.A/255d));
        }).Distinct().ToArray();
    private static void ApplyReadableSurfaceAlpha()
    {
        if(Application.Current?.Resources is not { } resources)return;
        var requested=_transparencyEnabled?_transparencyPercent:100;
        if(_customBackgroundActive && !_transparencyEnabled)requested=_customBackgroundMaxPanelOpacityPercent;
        var surfaces=new[]{Rgb(ReadColor(resources,"PanelBrush")),Rgb(ReadColor(resources,"SideBrush"))};
        var foregrounds=new[]{"TextPrimaryBrush","TextSecondaryBrush","SuccessTextBrush","WarningTextBrush","DangerBrush"}.Select(key=>Rgb(ReadColor(resources,key))).ToArray();
        var safe=SystemParameters.HighContrast?100:ThemeReadabilityPolicy.SafeSurfaceOpacity(surfaces,foregrounds,requested,5);
        foreach(var key in new[]{"PanelBrush","SideBrush"})PutColor(resources,key,Rgb(ReadColor(resources,key)),(byte)Math.Ceiling(safe*255d/100));
        // An action is a separate interaction surface; its foreground must not be blended with a wallpaper.
        PutColor(resources,"ButtonBackgroundBrush",Rgb(ReadColor(resources,"ButtonBackgroundBrush")));
    }
    private static void ApplyReadableTextAlpha()
    {
        if(Application.Current?.Resources is not { } resources)return;
        var backgrounds=BackgroundCandidates(resources,"PanelBrush","SideBrush");
        foreach(var key in new[]{"TextPrimaryBrush","TextSecondaryBrush"})
        {
            var color=Rgb(ReadColor(resources,key));
            var safe=SystemParameters.HighContrast?100:ThemeReadabilityPolicy.SafeTextOpacity(color,backgrounds,_textOpacityPercent,4.8);
            PutColor(resources,key,color,(byte)Math.Ceiling(safe*255d/100));
        }
        // Paired surfaces (actions, headers, warnings, inputs and list items) retain their own opaque foregrounds.
        foreach(var key in new[]{"ButtonForegroundBrush","SoftHeaderForegroundBrush","SuccessTextBrush","WarningTextBrush","DangerBrush"})PutColor(resources,key,Rgb(ReadColor(resources,key)));
    }
    private static (byte Background,byte Text) ReadableOverlayAlphas(Color surface,Color text,byte requestedBackground,byte requestedText)
    {
        if(SystemParameters.HighContrast)return (255,255);
        var foregrounds = new[] { "TextSecondaryBrush", "DangerBrush", "WarningTextBrush", "SuccessTextBrush" }
            .Select(key => Rgb(ReadColor(Application.Current.Resources, key))).Append(Rgb(text)).ToArray();
        var background=ThemeReadabilityPolicy.SafeSurfaceOpacity(new[]{Rgb(surface)},foregrounds,(int)Math.Ceiling(requestedBackground*100d/255),5);
        var backgrounds=new[]{0u,0xFFFFFFu}.Select(under=>ThemeReadabilityPolicy.Composite(Rgb(surface),under,background/100d)).ToArray();
        var foreground=ThemeReadabilityPolicy.SafeTextOpacity(Rgb(text),backgrounds,(int)Math.Ceiling(requestedText*100d/255),4.8);
        return ((byte)Math.Ceiling(background*255d/100),(byte)Math.Ceiling(foreground*255d/100));
    }

    internal static double ReadableMaterialOpacity(FrameworkElement host, Color color, double requested)
    {
        if (SystemParameters.HighContrast) return 1;
        var labels = new[] { "TextPrimaryBrush", "TextSecondaryBrush", "PopupTextPrimaryBrush", "WarningTextBrush", "DangerBrush" }
            .Select(key => host.TryFindResource(key)).OfType<SolidColorBrush>().Select(brush => brush.Color).ToArray();
        for (var percent = (int)Math.Ceiling(Math.Clamp(requested, 0, 1) * 100); percent < 100; percent++)
        {
            var alpha = percent / 100d;
            bool Readable(uint underneath)
            {
                var fill = ThemeReadabilityPolicy.Composite(Rgb(color), underneath, alpha);
                return labels.All(label => ThemeReadabilityPolicy.Contrast(fill,
                    ThemeReadabilityPolicy.Composite(Rgb(label), fill, label.A / 255d)) >= 4.5);
            }
            if (Readable(0) && Readable(0xFFFFFF)) return alpha;
        }
        return 1;
    }
    private static int ResolveReadableWindowOpacity(int requested)
    {
        if(SystemParameters.HighContrast)return 100;
        if(Application.Current?.Resources is not { } resources || !resources.Contains("InputForegroundBrush"))return Math.Clamp(requested,50,100);
        var pairs=new List<(uint Foreground,uint Background)>();
        void Add(string foreground,string background)
        {
            if(resources[foreground] is not SolidColorBrush foregroundBrush)return;
            var fg=foregroundBrush.Color;
            var backgrounds=resources[background] switch
            {
                SolidColorBrush solid=>new[]{solid.Color},
                GradientBrush gradient=>gradient.GradientStops.Select(stop=>stop.Color).ToArray(),
                _=>Array.Empty<Color>()
            };
            foreach(var bg in backgrounds)foreach(var under in new[]{0u,0xFFFFFFu})
            {
                var surface=ThemeReadabilityPolicy.Composite(Rgb(bg),under,bg.A/255d);
                pairs.Add((ThemeReadabilityPolicy.Composite(Rgb(fg),surface,fg.A/255d),surface));
            }
        }
        foreach(var fg in new[]{"TextPrimaryBrush","TextSecondaryBrush","SuccessTextBrush","WarningTextBrush","DangerBrush"})
            foreach(var bg in new[]{"PanelBrush","SideBrush"})Add(fg,bg);
        Add("InputForegroundBrush","InputBackgroundBrush");Add("InputPlaceholderBrush","InputBackgroundBrush");
        Add("SelectionForegroundBrush","SelectionBackgroundBrush");Add("HoverForegroundBrush","HoverBackgroundBrush");
        Add("DisabledForegroundBrush","DisabledBackgroundBrush");Add("ButtonForegroundBrush","ButtonBackgroundBrush");Add("ButtonForegroundBrush","ButtonHoverBackgroundBrush");
        Add("AccentTextBrush","AccentBrush");Add("AccentTextBrush","AccentHoverBrush");Add("DangerForegroundBrush","DangerBrush");Add("DangerForegroundBrush","DangerHoverBrush");
        // Preview is scoped, but its published material tokens are painted in the same native window.
        // Include both palettes so a live brand switch cannot reintroduce low-contrast native alpha.
        foreach(var fg in new[]{"PreviewPrimaryTextBrush","PreviewSecondaryTextBrush"})
            foreach(var bg in new[]{"PreviewSurfaceBrush","PreviewCardBrush","PreviewHoverBrush"})Add(fg,bg);
        Add("PreviewSelectedTextBrush","PreviewSelectedBrush");Add("PreviewDisabledTextBrush","PreviewDisabledBrush");
        Add("PreviewActionTextBrush","PreviewActionBrush");Add("PreviewActionTextBrush","PreviewActionHoverBrush");
        return ThemeReadabilityPolicy.SafeWindowOpacity(pairs,requested);
    }
    internal static void RefreshReadableGlobalOpacity()
    {
        if(Application.Current is not { } app)return;
        var resolved=ResolveReadableWindowOpacity(_requestedGlobalOpacityPercent);
        if(resolved==CurrentGlobalOpacityPercent)return;
        CurrentGlobalOpacityPercent=resolved;
        foreach(Window window in app.Windows)ApplyGlobalOpacityToWindow(window);
    }
}
