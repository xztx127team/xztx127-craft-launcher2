using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Brand character is expressed by hierarchy and spacing, without shrinking translated text.</summary>
internal static class PreviewWorkspaceLayoutPolicy
{
    internal readonly record struct Layout(int Columns, double TileHeight, double Gap, double SummaryPadding,
        double MaximumWidth, bool CenterHeading, bool StackSummary, double NavigationHeight);

    internal static Layout Resolve(PreviewBrandStyle brand, double width, double height)
    {
        width = double.IsFinite(width) && width > 0 ? width : 640;
        height = double.IsFinite(height) && height > 0 ? height : 480;
        var narrow = width < 460;
        var compact = width < 760 || height < 520;
        return brand switch
        {
            PreviewBrandStyle.Microsoft => new(narrow ? 1 : width >= 820 ? 3 : 2, compact ? 126 : 142,
                compact ? 10 : 14, compact ? 16 : 20, double.PositiveInfinity, false, width < 600, 38),
            PreviewBrandStyle.Apple => new(narrow ? 1 : width >= 920 ? 3 : 2, compact ? 140 : 168,
                compact ? 12 : 16, compact ? 18 : 28, 1040, true, width < 720, 42),
            _ => new(narrow ? 1 : width >= 820 ? 3 : 2, compact ? 132 : 156,
                compact ? 10 : 14, compact ? 16 : 20, double.PositiveInfinity, false, width < 600, 38)
        };
    }
}
