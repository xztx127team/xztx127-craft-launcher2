using System.IO;

namespace XCL2.App.Services;

/// <summary>One read-only isolation decision for launch, previews, mods and imported instances.</summary>
public static class InstanceIsolationPolicy
{
    public static bool Resolve(string root, string versionId, bool defaultIsolation, IReadOnlyDictionary<string, bool> overrides)
    {
        ValidateVersionId(versionId);
        var directory = Path.Combine(root, "versions", versionId);
        var settings = InstanceConfigService.TryLoad(directory);
        if (settings?.IsolateVersion is bool explicitValue) return explicitValue;
        if (settings?.FollowGlobalIsolationDefault == true) return defaultIsolation;
        // An imported copy's worlds and mods live in its version directory, even if the optional settings file is damaged.
        if (File.Exists(Path.Combine(directory, "xcl-import-origin.json"))) return true;
        return overrides.TryGetValue(versionId, out var value) ? value : defaultIsolation;
    }

    public static void ValidateVersionId(string versionId)
    {
        var stem = versionId?.Split('.')[0].ToUpperInvariant() ?? "";
        if (string.IsNullOrWhiteSpace(versionId) || versionId is "." or ".." || versionId.TrimEnd(' ', '.') != versionId
            || versionId.Any(c => c < 32 || "\\/:<>\"|?*".Contains(c))
            || stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '1' and <= '9' or '¹' or '²' or '³'))
            throw new InvalidDataException("实例名称不是有效的单级目录名称。");
    }
}
