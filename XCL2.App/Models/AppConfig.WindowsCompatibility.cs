namespace XCL2.App.Models;

/// <summary>Persist explicit opt-in/opt-out separately from OS-dependent automatic behavior.</summary>
public enum WindowsCompatibilityMode
{
    Auto = 0,
    Enabled = 1,
    Disabled = 2,
    Custom = 3
}

/// <summary>Compatibility behavior only; never claims an unsupported runtime can boot.</summary>
public enum WindowsCompatibilityTarget
{
    Windows81 = 0,
    Windows8 = 1,
    Windows7 = 2,
    WindowsVista = 3,
    WindowsXp = 4,
    Windows2000 = 5,
    WindowsMe = 6
}

public partial class AppConfig
{
    public WindowsCompatibilityMode WindowsCompatibilityMode { get; set; } = WindowsCompatibilityMode.Auto;
    public WindowsCompatibilityTarget WindowsCompatibilityTarget { get; set; } = WindowsCompatibilityTarget.Windows7;
}
