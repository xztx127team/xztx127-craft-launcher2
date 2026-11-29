using XCL2.App.Models;

namespace XCL2.App.Services;

internal static class LaunchArgumentTemplatePolicy
{
    internal static bool HasGameTemplate(VersionDetail detail)
        => detail.Arguments?.Game is { Count: > 0 } || !string.IsNullOrWhiteSpace(detail.MinecraftArgumentsLegacy);

    internal static bool NeedsLegacyBase(VersionDetail detail)
        => !string.IsNullOrWhiteSpace(detail.MinecraftArgumentsLegacy) &&
           !(detail.Arguments?.Game?.Any(value =>
               value?.ToString()?.Contains("--username", StringComparison.Ordinal) == true ||
               value?.ToString()?.Contains("${auth_player_name}", StringComparison.Ordinal) == true) ?? false);

    internal static void FillMissingArguments(VersionDetail local, VersionDetail? reference)
    {
        if (reference == null || !string.Equals(local.MainClass, reference.MainClass, StringComparison.Ordinal) || HasGameTemplate(local)) return;
        local.MinecraftArgumentsLegacy = reference.MinecraftArgumentsLegacy;
        local.Arguments ??= new();
        local.Arguments.Game = reference.Arguments?.Game?.ToList();
        if (local.Arguments.Jvm is not { Count: > 0 }) local.Arguments.Jvm = reference.Arguments?.Jvm?.ToList();
    }
}
