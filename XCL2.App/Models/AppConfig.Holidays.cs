namespace XCL2.App.Models;

public partial class AppConfig
{
    public Dictionary<string,int> HolidayBestMoves { get; set; } = new();
    public List<string> HiddenHolidayIds { get; set; } = new();
    public Dictionary<string,string> HolidayDecorations { get; set; } = new();
    public bool ShowAllRegionalHolidays { get; set; }
}
