namespace XCL2.App.Services;

/// <summary>Opaque role pairs and contrast calculations, independent of WPF and the current display.</summary>
public static class ThemeReadabilityPolicy
{
    public static uint Mix(uint a,uint b,double amountOfB)
    {
        amountOfB=Math.Clamp(amountOfB,0,1);
        uint Channel(int shift)=>(uint)Math.Clamp((int)Math.Round(((a>>shift)&255)*(1-amountOfB)+((b>>shift)&255)*amountOfB),0,255);
        return Channel(16)<<16|Channel(8)<<8|Channel(0);
    }
    public static uint Composite(uint foreground,uint background,double opacity)=>Mix(background,foreground,opacity);
    public static double Contrast(uint first,uint second)
    {
        static double Linear(uint c) { var v=c/255d;return v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4); }
        static double Luminance(uint rgb)=>.2126*Linear((rgb>>16)&255)+.7152*Linear((rgb>>8)&255)+.0722*Linear(rgb&255);
        var a=Luminance(first);var b=Luminance(second);return (Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);
    }
    public static uint Ensure(uint foreground,IReadOnlyList<uint> backgrounds,double minimum=4.5)
    {
        if(backgrounds.Count==0||backgrounds.All(bg=>Contrast(foreground,bg)>=minimum))return foreground&0xFFFFFF;
        double Score(uint color)=>backgrounds.Min(bg=>Contrast(color,bg));
        uint target=Score(0)>=Score(0xFFFFFF)?0u:0xFFFFFFu;
        // Search quantized colors; do not return a rounded binary-search value below the promised ratio.
        for(var step=1;step<=255;step++) { var color=Mix(foreground,target,step/255d);if(Score(color)>=minimum)return color; }
        return target;
    }
    public static int SafeTextOpacity(uint foreground,IReadOnlyList<uint> backgrounds,int requested,double minimum=4.5)
    {
        for(var percent=Math.Clamp(requested,0,100);percent<=100;percent++)
            if(backgrounds.All(bg=>Contrast(Composite(foreground,bg,percent/100d),bg)>=minimum))return percent;
        return 100;
    }
    public static int SafeSurfaceOpacity(IReadOnlyList<uint> surfaces,IReadOnlyList<uint> foregrounds,int requested,double minimum=4.5)
    {
        for(var percent=Math.Clamp(requested,0,100);percent<=100;percent++)
            if(surfaces.All(surface=>new[]{0u,0xFFFFFFu}.All(under=>foregrounds.All(fg=>Contrast(fg,Composite(surface,under,percent/100d))>=minimum))))return percent;
        return 100;
    }
    public static int SafeWindowOpacity(IReadOnlyList<(uint Foreground,uint Background)> pairs,int requested,double minimum=4.5)
    {
        for(var percent=Math.Clamp(requested,0,100);percent<=100;percent++)
        {
            // Layered-window alpha is an integer byte; validate the same rounded value sent to Windows.
            var alpha=Math.Round(percent*255d/100)/255d;
            if(pairs.All(pair=>new[]{0u,0xFFFFFFu}.All(under=>Contrast(Composite(pair.Foreground,under,alpha),Composite(pair.Background,under,alpha))>=minimum)))return percent;
        }
        return 100;
    }
    public static IReadOnlyDictionary<string,uint> Resolve(IReadOnlyDictionary<string,uint> seed, bool? darkMode = null)
    {
        uint Read(string key)=>seed[key]&0xFFFFFF;
        var panel=Read("PanelBrush");var side=Read("SideBrush");var surfaces=new[]{panel,side};
        // Theme text has a stable neutral color; brand colors belong to surfaces and status indicators.
        var dark = darkMode ?? (Contrast(0xFFFFFF, panel) > Contrast(0, panel));
        var primary = Ensure(dark ? 0xFFFFFFu : 0u, surfaces, 7);
        var secondary = Ensure(Read("TextSecondaryBrush"), surfaces, 5.5);
        var accent=Ensure(Read("AccentBrush"),surfaces,5.5);
        var accentText=Ensure(primary,new[]{accent},5.5);
        var accentHover=Ensure(Read("AccentHoverBrush"),new[]{panel,side,accentText},5.5);
        var hover=Mix(side,accent,.10);var selection=Mix(side,accent,.18);
        var inputText=primary;
        // Preserve material hue while making both interaction states readable with the same foreground.
        hover=Ensure(hover,new[]{inputText},7);selection=Ensure(selection,new[]{inputText},7);
        primary=inputText;
        var button=Read("ButtonBackgroundBrush");var buttonHover=Read("ButtonHoverBackgroundBrush");
        var buttonText=Ensure(Read("ButtonForegroundBrush"),new[]{button,buttonHover},5.5);
        button=Ensure(button,new[]{buttonText},5.5);buttonHover=Ensure(buttonHover,new[]{buttonText},5.5);
        var warningBanner=Read("WarningBannerBrush");
        var warning=Ensure(Read("WarningTextBrush"),new[]{panel,side,warningBanner},5.5);
        var danger=Ensure(Read("DangerBrush"),surfaces,5.5);
        var dangerText=Ensure(primary,new[]{danger},5.5);var dangerHover=Ensure(Mix(danger,dangerText,.12),new[]{dangerText},5.5);
        var disabled=Mix(side,panel,.5);var disabledText=Ensure(Mix(primary,disabled,.38),new[]{disabled},4.5);
        return new Dictionary<string,uint>(StringComparer.Ordinal)
        {
            ["TextPrimaryBrush"]=primary,["TextSecondaryBrush"]=secondary,["AccentBrush"]=accent,["AccentHoverBrush"]=accentHover,
            ["AccentTextBrush"]=accentText,["GlowSoftBrush"]=hover,
            ["SuccessTextBrush"]=Ensure(Read("SuccessTextBrush"),surfaces,5.5),["WarningTextBrush"]=warning,["DangerBrush"]=danger,
            ["DangerHoverBrush"]=dangerHover,["DangerForegroundBrush"]=dangerText,
            ["ButtonBackgroundBrush"]=button,["ButtonHoverBackgroundBrush"]=buttonHover,["ButtonForegroundBrush"]=buttonText,
            ["SoftHeaderBrush"]=button,["SoftHeaderForegroundBrush"]=buttonText,
            ["InputBackgroundBrush"]=side,["InputForegroundBrush"]=inputText,["InputPlaceholderBrush"]=Ensure(secondary,new[]{side},5.5),
            ["InputBorderBrush"]=Ensure(Read("BorderBrush2"),new[]{side},3),["InputFocusBrush"]=Ensure(accent,new[]{side},4.5),
            ["PopupSurfaceBrush"]=panel,["PopupForegroundBrush"]=primary,["HoverBackgroundBrush"]=hover,["HoverForegroundBrush"]=inputText,
            ["SelectionBackgroundBrush"]=selection,["SelectionForegroundBrush"]=inputText,
            ["DisabledBackgroundBrush"]=disabled,["DisabledForegroundBrush"]=disabledText
        };
    }
}
