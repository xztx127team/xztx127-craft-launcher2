using System.IO;
using System.Text.Json.Nodes;

namespace XCL2.App.Services.Plugins;

internal static class PluginUpgradeManifest
{
    internal static Version PreserveApiRange(JsonObject manifest)
    {
        var minimum = ReadVersion(manifest["minApiVersion"]?.GetValue<string>()) ?? new Version(2, 0);
        if (minimum < new Version(2, 0)) minimum = new Version(2, 0);
        var maximum = ReadVersion(manifest["maxApiVersion"]?.GetValue<string>());
        if (maximum != null && maximum < minimum)
            throw new InvalidDataException("最大 API 版本不能小于最低版本。");
        // Migrating a manifest does not rewrite binary calls. Keep the author's
        // narrower compatibility range; never silently claim an incompatible API.
        manifest["minApiVersion"] = minimum.ToString(2);
        return minimum;
    }

    private static Version? ReadVersion(string? text)
    {
        if (text == null) return null;
        if (!Version.TryParse(text, out var version) || version.Build >= 0)
            throw new InvalidDataException("API 版本必须使用 major.minor。");
        return version;
    }
}
