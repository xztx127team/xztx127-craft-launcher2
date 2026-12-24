namespace XCL2.App.Models;

public partial class AppConfig
{
    public Dictionary<string,int> HolidayBestMoves { get; set; } = new();
    public List<string> HiddenHolidayIds { get; set; } = new();
    public Dictionary<string,string> HolidayDecorations { get; set; } = new();
    public Dictionary<string, int> HolidayMouseBindings { get; set; } = new();
    public Dictionary<string, string> HolidayFireworkLayouts { get; set; } = new();
    public int HolidayCardPixels { get; set; } = 440;
    public bool HolidayAutoIgnite { get; set; }
    public int LastChangjinNoticeYear { get; set; }
    public bool ShowAllRegionalHolidays { get; set; }
}
