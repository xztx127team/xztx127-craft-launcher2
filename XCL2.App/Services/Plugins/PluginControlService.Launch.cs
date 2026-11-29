namespace XCL2.App.Services.Plugins;

public sealed partial class PluginControlService
{
    /// <summary>Kept for API compatibility. Plugins cannot start non-sandbox host/game processes.</summary>
    public Task<PluginLaunchAcceptance> LaunchSelectedAsync(CancellationToken ct = default) =>
        Task.FromException<PluginLaunchAcceptance>(PluginExecutionPolicy.HostExecutionDenied("launcher.launch"));
}
