using XCL2.App.Models;

namespace XCL2.App.Services;

public partial class InstanceSettings
{
    /// <summary>Explicit null bulk selection supersedes legacy ID-only overrides/import fallback.</summary>
    public bool FollowGlobalIsolationDefault { get; set; }
    public InstanceDirectoryIsolationOverrides DirectoryIsolation { get; set; } = new();
    /// <summary>Null follows global; empty disables quick play; otherwise a save directory basename.</summary>
    public string? AutoJoinWorldName { get; set; }
}
