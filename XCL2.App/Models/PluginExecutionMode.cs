namespace XCL2.App.Models;

/// <summary>OS execution authority is independent of broker API grants. Zero/unknown persisted state never elevates a plugin.</summary>
public enum PluginExecutionMode
{
    Sandbox = 0,
    UserProcess = 1,
    Administrator = 2,
    DeviceUserProcess = 3
}
