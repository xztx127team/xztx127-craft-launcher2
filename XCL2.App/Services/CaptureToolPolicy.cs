using XCL2.App.Models;

namespace XCL2.App.Services;

public static class CaptureToolPolicy
{
    // Persisted tool IDs must never change when new tools are appended.
    public const int TabIndex = ToolboxVisibilityPolicy.CaptureTabIndex;
    public static bool Migrate(AppConfig cfg)
    {
        cfg.Capture ??= new();
        if (cfg.ToolboxPinnedTabOrder == null && cfg.ToolboxVisibleCount == 7 && !cfg.ToolboxPreferencesCustomized)
            cfg.ToolboxPinnedTabOrder = new() { 0, 1, 2, 3, 35, 4, TabIndex };
        if (cfg.CaptureToolDefaultMigrated) return false;
        var legacy = new[] { 0, 1, 2, 3, 33, 35 };
        bool untouched = !cfg.ToolboxPreferencesCustomized && cfg.ToolboxVisibleCount == 6
            && (cfg.ToolboxPinnedTabOrder == null || cfg.ToolboxPinnedTabOrder.SequenceEqual(legacy))
            && !cfg.ToolboxShowAllTools && !cfg.EnableRecentToolHistory
            && (cfg.FavoriteToolTabs?.Count ?? 0) == 0;
        if (untouched)
        {
            // Preserve the six buttons actually visible under the old importance filter.
            cfg.ToolboxPinnedTabOrder = new() { 0, 1, 2, 3, 35, 4, TabIndex };
            cfg.ToolboxVisibleCount = 7;
        }
        cfg.CaptureToolDefaultMigrated = true;
        return true;
    }
}
