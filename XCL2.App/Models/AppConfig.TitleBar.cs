namespace XCL2.App.Models;

public enum TitleBarBackgroundMode { Theme, Desktop, Launcher, Solid, Image }
public enum TitleBarImageFocus { Center, Top, Bottom }

internal sealed record TitleBarAppearance(
    TitleBarBackgroundMode Background, int Opacity, string Color, string ImagePath,
    TitleBarImageFocus ImageFocus, int ImageTint, bool CenterTitle, bool ShowIcon, bool CompactTools)
{
    internal static TitleBarAppearance Read(AppConfig config) => new(
        config.TitleBarBackground, config.TitleBarOpacityPercent, config.TitleBarColor, config.TitleBarImagePath,
        config.TitleBarImageFocus, config.TitleBarImageTintPercent, config.TitleBarCenterTitle,
        config.TitleBarShowIcon, config.TitleBarCompactTools);
}

public partial class AppConfig
{
    private TitleBarBackgroundMode _titleBarBackground;
    private int _titleBarOpacityPercent = 65;
    private string _titleBarColor = "#243247";
    private TitleBarImageFocus _titleBarImageFocus;
    private int _titleBarImageTint;
    public TitleBarBackgroundMode TitleBarBackground
    {
        get => _titleBarBackground;
        set => _titleBarBackground = Enum.IsDefined(value) ? value : TitleBarBackgroundMode.Theme;
    }
    public int TitleBarOpacityPercent { get => _titleBarOpacityPercent; set => _titleBarOpacityPercent = Math.Clamp(value, 0, 100); }
    public string TitleBarColor
    {
        get => _titleBarColor;
        set => _titleBarColor = value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit)
            ? value.ToUpperInvariant() : "#243247";
    }
    public string TitleBarImagePath { get; set; } = "";
    public bool TitleBarShowIcon { get; set; } = true;
    public bool TitleBarCenterTitle { get; set; }
    public bool TitleBarCompactTools { get; set; }
    public TitleBarImageFocus TitleBarImageFocus
    {
        get => _titleBarImageFocus;
        set => _titleBarImageFocus = Enum.IsDefined(value) ? value : TitleBarImageFocus.Center;
    }
    public int TitleBarImageTintPercent
    {
        get => _titleBarImageTint;
        set => _titleBarImageTint = Math.Clamp(value, 0, 100);
    }
}
