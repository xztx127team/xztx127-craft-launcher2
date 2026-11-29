namespace XCL2.App.Services.Plugins;

/// <summary>Retains recognition of the retired switch so it cannot enter normal app startup.</summary>
internal static class PluginUserProcessHost
{
    internal const string Argument = "--xcl-plugin-process-host";
    // No parsing, named-pipe connection or process creation is allowed here.
    // Ordinary-user and administrator plugin execution are permanently disabled.
    internal static int Run(string[] arguments) => 2;
}
