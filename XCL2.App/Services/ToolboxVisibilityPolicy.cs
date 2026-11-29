namespace XCL2.App.Services;

public static class ToolboxVisibilityPolicy
{
    public const int CaptureTabIndex = 104;
    public const int WindowPinTabIndex = CaptureTabIndex + 1;
    public const int NbtTabIndex = WindowPinTabIndex + 1;
    // Skin/achievement assets, downloads, loaders, system tools, server tests and JVM setup.
    public static bool IsImportant(int tab) => tab is NbtTabIndex or WindowPinTabIndex or CaptureTabIndex or 0 or 1 or 2 or 3 or 4 or 8 or 11 or 13 or 14 or 35 or 36;
    public static bool IsVisible(int tab, bool showAll) => showAll || IsImportant(tab);
}
