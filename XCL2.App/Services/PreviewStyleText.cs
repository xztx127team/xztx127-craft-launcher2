using XCL2.App.Models;

namespace XCL2.App.Services;

internal static class PreviewStyleText
{
    internal static string Name(PreviewBrandStyle brand) => brand switch
    {
        PreviewBrandStyle.Microsoft => Loc.T("Str_Preview_StyleMicrosoft", "微软式"),
        PreviewBrandStyle.Apple => Loc.T("Str_Preview_StyleApple", "苹果式"),
        _ => Loc.T("Str_Preview_StyleStandard", "普通式")
    };

    internal static string Traits(PreviewStylePreferences value)
    {
        var praise = value.Brand switch
        {
            PreviewBrandStyle.Microsoft => Loc.T("Str_Preview_PraiseMicrosoft", "圆角分组、清楚的层级与 Fluent 风格控件：熟悉的效率感。"),
            PreviewBrandStyle.Apple => Loc.T("Str_Preview_PraiseApple", "通透玻璃、悬浮卡片与灵动岛：状态也有仪式感。"),
            _ => Loc.T("Str_Preview_PraiseStandard", "清晰字体、紧凑留白与直接的操作：启动游戏更专注。")
        };
        var teasing = value.Brand switch
        {
            PreviewBrandStyle.Microsoft => Loc.T("Str_Preview_TeasingMicrosoft", "圆角很统一，设置也很丰富——今天又发现一个开关。"),
            PreviewBrandStyle.Apple => Loc.T("Str_Preview_TeasingApple", "玻璃擦得很亮，状态岛偶尔也想当主角。"),
            _ => Loc.T("Str_Preview_TeasingStandard", "没有华丽登场，按钮只想早点下班。")
        };
        return string.Join("\n", new[] { value.ShowPraise ? praise : null, value.ShowTeasing ? teasing : null }.Where(s => s != null));
    }

    internal static string Description(PreviewBrandStyle brand) => brand switch
    {
        PreviewBrandStyle.Microsoft => Loc.T("Str_Preview_StyleDescMicrosoft", "清晰分组 · Fluent 圆角"),
        PreviewBrandStyle.Apple => Loc.T("Str_Preview_StyleDescApple", "通透材质 · 灵动岛"),
        _ => Loc.T("Str_Preview_StyleDescStandard", "紧凑清晰 · 轻量直接")
    };
}
