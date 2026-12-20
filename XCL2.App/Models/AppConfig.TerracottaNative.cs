namespace XCL2.App.Models;

public partial class AppConfig
{
    public bool CloseTerracottaOnLeave { get; set; }
    public string TerracottaPlayerName { get; set; } = "";
    public string TerracottaPublicNodes { get; set; } = "";
}
