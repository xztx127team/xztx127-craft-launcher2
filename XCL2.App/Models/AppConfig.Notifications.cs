namespace XCL2.App.Models;

public enum DialogDelivery { Popup, Bubble, Silent }
public partial class AppConfig
{
    public Dictionary<string, DialogDelivery> DialogDeliveryRules { get; set; } = new();
    public int NotificationBubbleCorner { get; set; } = 3;
    public int NotificationButtonCorner { get; set; } = 3;
    public int NotificationButtonScale { get; set; } = 100;
    public int NotificationButtonInset { get; set; } = 20;
    public bool NotificationButtonCustomPosition { get; set; }
    public double NotificationButtonX { get; set; } = 1;
    public double NotificationButtonY { get; set; } = 1;
    public double NotificationButtonWidth { get; set; } = 118;
    public double NotificationButtonHeight { get; set; } = 38;
    public bool RefractiveGlassEnabled { get; set; }
    public int GlassRefractionPercent { get; set; } = 55;
}
