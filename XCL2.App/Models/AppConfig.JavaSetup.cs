namespace XCL2.App.Models;

public partial class AppConfig
{
    public bool SuppressMissingJavaPrompt { get; set; }
    public string PreferredJavaPackageKind { get; set; } = "Jdk";
    public bool InitialHardwareReportShown { get; set; }
}
