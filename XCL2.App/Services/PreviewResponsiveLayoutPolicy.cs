namespace XCL2.App.Services;

/// <summary>All measurements are the arranged WPF viewport in device-independent units, after UI zoom.
/// Never apply a second scale or shrink text to make a page fit.</summary>
internal static class PreviewResponsiveLayoutPolicy
{
    internal sealed record ShellLayout(bool StackNavigation, bool HideBrand, bool Compact,
        double Gutter, double HeaderPaddingX, double HeaderPaddingY, double TabMinimumWidth,
        double TabPaddingX, double TabPaddingY, bool ShowStatusIsland, double IslandWidth, double IslandDetailsHeight);
    internal static ShellLayout Shell(double width, double height)
    {
        width = Valid(width, 854); height = Valid(height, 440);
        var compact = width < 1000 || height < 600;
        var gutter = compact ? 8d : 12d;
        var paddingX = compact ? 10d : 16d;
        return new(width < 680, width < 350, compact, gutter, paddingX, compact ? 6 : 10,
            compact ? 52 : 64, compact ? 10 : 14, compact ? 6 : 8,
            height >= 360, Math.Max(80, Math.Min(440, width - 2 * gutter - 2 * paddingX - 16)),
            Math.Clamp(height * .16, 56, 120));
    }
    internal static double PagePadding(double width, double height) => Valid(width, 640) < 540 || Valid(height, 480) < 380 ? 12 :
        width < 900 || height < 600 ? 16 : 24;
    internal static bool CompactDownloads(double width) => Valid(width, 854) < 760;
    internal static bool NarrowDownloads(double width) => Valid(width, 854) < 540;
    internal static double DownloadCanvasHeight(double width, double height)
    {
        width = Valid(width, 854); height = Valid(height, 480);
        // Finite results height keeps virtualization intact. Only genuinely short pages get an outer scroll.
        var minimum = width < 420 ? 520d : width < 760 ? 460d : 400d;
        return Math.Max(height, minimum);
    }
    internal static double PluginCardWidth(double availableWidth, bool dense)
    {
        var available = Math.Max(80, Valid(availableWidth, 240));
        var preferred = dense ? 220d : 260d;
        var columns = Math.Max(1, (int)Math.Floor((available + 10) / (preferred + 10)));
        return Math.Max(40, (available - columns * 10) / columns);
    }
    private static double Valid(double value, double fallback) => double.IsFinite(value) && value > 0 ? value : fallback;
}
