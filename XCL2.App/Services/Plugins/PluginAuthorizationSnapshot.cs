using System.Collections.Immutable;
using XCL2.App.Models;

namespace XCL2.App.Services.Plugins;

internal sealed record PluginAuthorizationSnapshot(PluginMetadata Metadata, PluginPermissionReview Review,
    string Fingerprint, PluginExecutionMode ExecutionMode, bool NeedsReview, ImmutableArray<string> Warnings)
{
    internal string PayloadFingerprint { get; init; } = "";
}
