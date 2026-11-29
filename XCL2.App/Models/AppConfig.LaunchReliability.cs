namespace XCL2.App.Models;

/// <summary>Only controls launch inspection/repair traffic, independently of account type.</summary>
public enum LaunchCheckNetworkMode { Automatic, Offline, Online }

public partial class AppConfig
{
    public LaunchCheckNetworkMode LaunchCheckNetworkMode { get; set; } = LaunchCheckNetworkMode.Automatic;
    public bool OfferExpandedCheckAfterCrash { get; set; } = true;
}
