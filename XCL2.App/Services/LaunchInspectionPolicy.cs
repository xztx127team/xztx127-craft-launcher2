using XCL2.App.Models;

namespace XCL2.App.Services;

internal static class LaunchInspectionPolicy
{
    internal static bool MayUseNetwork(LaunchCheckNetworkMode mode, bool networkAvailable) => mode switch
    {
        LaunchCheckNetworkMode.Offline => false,
        LaunchCheckNetworkMode.Online => true,
        _ => networkAvailable
    };

    internal static bool ShouldOfferExpandedCheck(bool enabled, bool previousCrash, IntegrityCheckMode current)
        => enabled && previousCrash && current != IntegrityCheckMode.Strict;
}
