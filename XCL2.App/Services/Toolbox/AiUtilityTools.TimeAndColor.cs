using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

internal static partial class AiUtilityTools
{
    private static void RegisterTimeAndColor(AiToolRegistry r)
    {
        r.Add("time_parse_iso", "utility", "解析带时区偏移的 ISO 8601 时间（如 2026-01-01T12:30:00+08:00），返回 UTC、Unix 秒数与毫秒数。", "time:string", AiToolScope.Pure,
            (c, a, ct) => ParseIso(a));
        r.Add("time_from_unix", "utility", "将 Unix 整数时间戳转为 UTC ISO 时间，unit 可选 s（默认）或 ms。", "timestamp:number unit?:string", AiToolScope.Pure,
            (c, a, ct) => FromUnix(a));
        r.Add("time_convert_zone", "utility", "将带偏移的 ISO 时间转为指定系统时区，zone 如 Asia/Shanghai 或 Pacific Standard Time。", "time:string zone:string", AiToolScope.Pure,
            (c, a, ct) => ConvertZone(a));
        r.Add("time_difference", "utility", "计算两个带偏移的 ISO 时间之间经过的实时时长，正数表示 end 较晚。", "start:string end:string", AiToolScope.Pure,
            (c, a, ct) => TimeDifference(a));
        r.Add("time_add_duration", "utility", "给带时区偏移的 ISO 时间加减指定秒数，保留输入偏移。", "time:string seconds:number", AiToolScope.Pure,
            (c, a, ct) => AiToolResult.Text(Instant(a, "time").AddSeconds(Number(a, "seconds")).ToString("o", Invariant)));
        r.Add("time_iso_week", "utility", "计算公历日期 yyyy-MM-dd 对应的 ISO 周年、周数、星期数（周一为 1）。", "date:string", AiToolScope.Pure,
            (c, a, ct) => IsoWeek(a));
        r.Add("version_compare_semver", "utility", "比较两个严格 SemVer 2.0.0 版本（例 1.2.0-rc.1）。返回 -1、0 或 1，忽略构建元数据。", "left:string right:string", AiToolScope.Pure,
            (c, a, ct) => CompareVersions(a));
        r.Add("color_convert", "utility", "将不透明 sRGB 十六进制颜色转为标准 #RRGGBB、RGB 字节和 HSL（角度与百分比）。支持 #RGB 简写。", "hex:string", AiToolScope.Pure,
            (c, a, ct) => ColorFormats(a));
        r.Add("color_contrast", "utility", "计算两个不透明 sRGB 十六进制颜色的相对亮度、对比度，以及 WCAG 普通与大号文本的 AA/AAA 阈值结果。", "foreground:string background:string", AiToolScope.Pure,
            (c, a, ct) => Contrast(a));
        r.Add("color_mix", "utility", "在线性光 sRGB 中混合两个不透明十六进制颜色，weight 为第二个颜色的权重（0 到 1）。", "first:string second:string weight:number", AiToolScope.Pure,
            (c, a, ct) => MixColor(a));
    }

    private static readonly string[] IsoFormats =
    {
        "yyyy-MM-dd'T'HH:mmzzz", "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"
    };

    private static DateTimeOffset Instant(JsonElement a, string key)
    {
        var value = Str(a, key, 64);
        if (value.EndsWith('Z')) value = value[..^1] + "+00:00";
        if (!DateTimeOffset.TryParseExact(value, IsoFormats, Invariant, DateTimeStyles.None, out var instant))
            throw new FormatException($"{key} 需要 ISO 日期、时间及显式 Z 或 ±HH:mm 偏移。");
        return instant;
    }

    private static AiToolResult ParseIso(JsonElement a)
    {
        var value = Instant(a, "time");
        return AiToolResult.Json(new { utc = value.UtcDateTime.ToString("o", Invariant), unix_seconds = value.ToUnixTimeSeconds(),
            unix_milliseconds = value.ToUnixTimeMilliseconds(), offset_minutes = (int)value.Offset.TotalMinutes });
    }

    private static AiToolResult FromUnix(JsonElement a)
    {
        if (!a.GetProperty("timestamp").TryGetInt64(out var timestamp))
            throw new ArgumentException("timestamp 必须是 64 位整数。");
        var value = Choice(a, "unit", "s") switch
        {
            "s" => DateTimeOffset.FromUnixTimeSeconds(timestamp), "ms" => DateTimeOffset.FromUnixTimeMilliseconds(timestamp),
            _ => throw new ArgumentException("unit 应为 s 或 ms。")
        };
        return AiToolResult.Text(value.UtcDateTime.ToString("o", Invariant));
    }

    private static AiToolResult ConvertZone(JsonElement a)
    {
        var value = Instant(a, "time");
        var zone = TimeZoneInfo.FindSystemTimeZoneById(Nonempty(a, "zone", 128));
        var converted = TimeZoneInfo.ConvertTime(value, zone);
        return AiToolResult.Json(new { zone = zone.Id, time = converted.ToString("o", Invariant),
            daylight_saving = zone.IsDaylightSavingTime(value) });
    }

    private static AiToolResult TimeDifference(JsonElement a)
    {
        var delta = Instant(a, "end") - Instant(a, "start");
        return AiToolResult.Json(new { duration = delta.ToString("c", Invariant), seconds = delta.TotalSeconds, days = delta.TotalDays });
    }

    private static AiToolResult IsoWeek(JsonElement a)
    {
        var date = DateTime.ParseExact(Str(a, "date", 10), "yyyy-MM-dd", Invariant, DateTimeStyles.None);
        return AiToolResult.Json(new { week_year = ISOWeek.GetYear(date), week = ISOWeek.GetWeekOfYear(date),
            weekday = ((int)date.DayOfWeek + 6) % 7 + 1 });
    }

    private sealed record VersionParts(string[] Core, string[] Prerelease);
    private static readonly Regex VersionSyntax = new(
        @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(200));

    private static VersionParts VersionPartsOf(string input)
    {
        var match = VersionSyntax.Match(input);
        if (!match.Success) throw new FormatException("版本需符合 SemVer 2.0.0 的 major.minor.patch 格式。");
        var pre = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : Array.Empty<string>();
        if (pre.Any(s => s.Length > 1 && s[0] == '0' && s.All(char.IsAsciiDigit)))
            throw new FormatException("纯数字预发行标识不能有前导零。");
        return new VersionParts(new[] { match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value }, pre);
    }

    private static int NumericIdentifier(string first, string second) => first.Length == second.Length
        ? Math.Sign(string.CompareOrdinal(first, second)) : first.Length.CompareTo(second.Length);

    private static AiToolResult CompareVersions(JsonElement a)
    {
        var first = VersionPartsOf(Str(a, "left", 256));
        var second = VersionPartsOf(Str(a, "right", 256));
        for (var i = 0; i < 3; i++)
        {
            int order = NumericIdentifier(first.Core[i], second.Core[i]);
            if (order != 0) return AiToolResult.Json(Math.Sign(order));
        }
        if (first.Prerelease.Length == 0 || second.Prerelease.Length == 0)
            return AiToolResult.Json((first.Prerelease.Length == 0 ? 1 : 0) - (second.Prerelease.Length == 0 ? 1 : 0));
        for (int i = 0; i < Math.Min(first.Prerelease.Length, second.Prerelease.Length); i++)
        {
            string x = first.Prerelease[i], y = second.Prerelease[i];
            bool xn = x.All(char.IsAsciiDigit), yn = y.All(char.IsAsciiDigit);
            int order = xn && yn ? NumericIdentifier(x, y) : xn != yn ? (xn ? -1 : 1) : string.CompareOrdinal(x, y);
            if (order != 0) return AiToolResult.Json(Math.Sign(order));
        }
        return AiToolResult.Json(Math.Sign(first.Prerelease.Length.CompareTo(second.Prerelease.Length)));
    }

    private readonly record struct Rgb(byte R, byte G, byte B)
    {
        internal string Hex => $"#{R:X2}{G:X2}{B:X2}";
        internal double Luminance => .2126 * LinearLight(R) + .7152 * LinearLight(G) + .0722 * LinearLight(B);
    }

    private static Rgb ParseColor(JsonElement a, string key)
    {
        var value = Str(a, key, 7);
        if (value.StartsWith('#')) value = value[1..];
        if (value.Length == 3) value = string.Concat(value.Select(ch => new string(ch, 2)));
        if (value.Length != 6) throw new FormatException("颜色格式为 #RRGGBB 或 #RGB。");
        var bytes = Convert.FromHexString(value);
        return new Rgb(bytes[0], bytes[1], bytes[2]);
    }

    private static double LinearLight(byte channel)
    {
        double value = channel / 255.0;
        return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
    }

    private static byte SrgbByte(double linear)
    {
        double value = linear <= .0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1.0 / 2.4) - .055;
        return (byte)Math.Clamp((int)Math.Round(value * 255), 0, 255);
    }

    private static AiToolResult ColorFormats(JsonElement a)
    {
        var color = ParseColor(a, "hex");
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        var l = (min + max) / 2.0;
        var s = delta == 0 ? 0 : delta / (1 - Math.Abs(2 * l - 1));
        double hue = 0;
        if (delta != 0)
        {
            if (max == r) hue = (g - b) / delta;
            else if (max == g) hue = (b - r) / delta + 2;
            else hue = (r - g) / delta + 4;
        }
        return AiToolResult.Json(new { hex = color.Hex, rgb = new { red = color.R, green = color.G, blue = color.B },
            hsl = new { hue = (hue * 60 + 360) % 360, saturation_percent = s * 100, lightness_percent = l * 100 } });
    }

    private static AiToolResult Contrast(JsonElement a)
    {
        var foreground = ParseColor(a, "foreground").Luminance;
        var background = ParseColor(a, "background").Luminance;
        var ratio = (Math.Max(foreground, background) + .05) / (Math.Min(foreground, background) + .05);
        return AiToolResult.Json(new { foreground_luminance = foreground, background_luminance = background, ratio,
            normal_aa = ratio >= 4.5, normal_aaa = ratio >= 7, large_aa = ratio >= 3, large_aaa = ratio >= 4.5 });
    }

    private static AiToolResult MixColor(JsonElement a)
    {
        var x = ParseColor(a, "first");
        var y = ParseColor(a, "second");
        var weight = Number(a, "weight");
        if (weight < 0 || weight > 1) throw new ArgumentException("weight 取值范围为 0 至 1。");
        byte Mix(byte first, byte second) => SrgbByte((1 - weight) * LinearLight(first) + weight * LinearLight(second));
        return AiToolResult.Text(new Rgb(Mix(x.R, y.R), Mix(x.G, y.G), Mix(x.B, y.B)).Hex);
    }
}
