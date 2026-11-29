namespace XCL2.App.Services;

internal static class ColorSelectionMath
{
    internal static (byte R, byte G, byte B) FromHsv(double hue, double saturation, double value)
    {
        hue = double.IsFinite(hue) ? ((hue % 360) + 360) % 360 : 0;
        saturation = double.IsFinite(saturation) ? Math.Clamp(saturation, 0, 1) : 0;
        value = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
        var chroma = value * saturation;
        var x = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = value - chroma;
        (double r, double g, double b) = hue switch
        {
            < 60 => (chroma, x, 0d), < 120 => (x, chroma, 0d),
            < 180 => (0d, chroma, x), < 240 => (0d, x, chroma),
            < 300 => (x, 0d, chroma), _ => (chroma, 0d, x)
        };
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    internal static (double Hue, double Saturation, double Value) ToHsv(byte r, byte g, byte b)
    {
        var max = Math.Max(r, Math.Max(g, b)) / 255d;
        var min = Math.Min(r, Math.Min(g, b)) / 255d;
        var delta = max - min;
        var hue = delta == 0 ? 0 : max == r / 255d ? 60 * ((g - b) / 255d / delta % 6)
            : max == g / 255d ? 60 * ((b - r) / 255d / delta + 2) : 60 * ((r - g) / 255d / delta + 4);
        return ((hue + 360) % 360, max == 0 ? 0 : delta / max, max);
    }
}
