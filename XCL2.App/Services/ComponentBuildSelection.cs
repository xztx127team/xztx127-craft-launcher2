using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Retain a compatible loader, including when only Minecraft changes.
/// If it is no longer available, require a choice rather than silently upgrading.</summary>
internal static class ComponentBuildSelection
{
    internal static ServerCoreBuild? Select(IReadOnlyList<ServerCoreBuild> builds,
        string currentMinecraft, string currentLoader, string? currentVersion,
        string targetMinecraft, string targetLoader, ServerCoreBuild? previousSelection = null)
    {
        if (previousSelection != null)
            return builds.FirstOrDefault(build => build.DisplayVersion == previousSelection.DisplayVersion
                && build.RawIdentifier == previousSelection.RawIdentifier);
        if (currentLoader != targetLoader)
            return builds.FirstOrDefault(build => build.IsRecommended) ?? builds.FirstOrDefault();
        var version = ComponentChangeDescription.NormalizeVersion(currentLoader, currentMinecraft, currentVersion);
        if (version.Length == 0) return null;
        return builds.FirstOrDefault(build =>
            ComponentChangeDescription.NormalizeVersion(targetLoader, targetMinecraft, build.DisplayVersion) == version);
    }
}
