using System.Globalization;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal sealed record LauncherHoliday(string Id, bool Chinese = false)
{
    internal string Name => Loc.T("Str_Festive_Name_" + Id, Id switch {
        "laba" => "腊八节", "double-ninth" => "重阳节", "spring-eve" => "除夕",
        "valentine" => LocalizationService.CurrentLanguageCode.StartsWith("zh") ? "情人节" : "Valentine’s Day", _ => Id });
}

internal static class HolidayCalendar
{
    internal static readonly LauncherHoliday[] Entries =
    {
        new("christmas"), new("new-year"), new("spring-festival", true),
        new("lantern-festival", true), new("dragon-boat", true), new("qixi", true),
        new("mid-autumn", true), new("childrens-day"), new("national-day", true), new("halloween"),
        new("laba", true), new("double-ninth", true), new("spring-eve", true), new("valentine")
    };

    internal static bool Allowed(LauncherHoliday item, AppConfig config) =>
        config.HiddenHolidayIds?.Contains(item.Id) != true &&
        (!item.Chinese || config.ShowAllRegionalHolidays ||
         LocalizationService.CurrentLanguageCode.Split('-')[0].ToLowerInvariant() is "zh" or "yue");

    internal static IEnumerable<string> OnDate(DateTime date)
    {
        var calendar = new ChineseLunisolarCalendar();
        if (date >= calendar.MinSupportedDateTime && date <= calendar.MaxSupportedDateTime)
        {
            // GetMonth returns the leap-month number itself. A leap month is never
            // treated as the corresponding festival month. After it, convert the
            // numbered month back to the ordinary lunar month number.
            int year = calendar.GetYear(date);
            int monthNumber = calendar.GetMonth(date);
            int leapMonth = calendar.GetLeapMonth(year);
            bool inLeapMonth = leapMonth > 0 && monthNumber == leapMonth;
            if (!inLeapMonth)
            {
                if (leapMonth > 0 && monthNumber > leapMonth) monthNumber--;
                var lunar = (monthNumber, calendar.GetDayOfMonth(date)) switch
                {
                    (1, 1) => "spring-festival", (1, 15) => "lantern-festival", (5, 5) => "dragon-boat",
                    (9, 9) => "double-ninth", (12, 8) => "laba", (7, 7) => "qixi", (8, 15) => "mid-autumn", _ => null
                };
                if (lunar != null) yield return lunar;
            }

            // The eve is the civil day immediately before lunar New Year's Day.
            // Looking at tomorrow avoids the old GetDayOfYear shortcut, which was
            // tied to the lunisolar year boundary and failed around leap months.
            if (date < calendar.MaxSupportedDateTime.Date)
            {
                var tomorrow = date.AddDays(1);
                int tomorrowYear = calendar.GetYear(tomorrow);
                int tomorrowMonth = calendar.GetMonth(tomorrow);
                int tomorrowLeap = calendar.GetLeapMonth(tomorrowYear);
                if (tomorrowLeap == 0 && tomorrowMonth == 1 && calendar.GetDayOfMonth(tomorrow) == 1)
                    yield return "spring-eve";
            }
        }
        var solar = (date.Month, date.Day) switch
        {
            (12, 24 or 25) => "christmas", (1, 1) => "new-year", (6, 1) => "childrens-day",
            (10, 1) => "national-day", (10, 31) => "halloween", (2,14) => "valentine", _ => null
        };
        if (solar != null) yield return solar;
    }
}
