using XCL2.App.Services;

namespace XCL2.App;

internal static class DesktopEntry
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Dedicated processes must not load launcher configuration, plugins, or the WPF dispatcher.
        if (args.Length > 0 && args[0] == WindowPinService.BrokerArgument)
            return WindowPinService.RunBroker(args);
        if (args is [Services.Plugins.PluginWorker.Argument])
            return Services.Plugins.PluginWorker.Run(args);
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
