namespace XCL2.App.Services;

/// <summary>Resolve a user color against a known opaque surface before choosing label contrast.</summary>
public static class AiFloatingColorPolicy
{
    public readonly record struct Palette(uint Background, uint Foreground, uint Border);
    public static Palette Resolve(uint color, byte opacity, bool outline, uint surface)
    {
        surface &= 0xFFFFFF;
        var fill = outline ? surface : ThemeReadabilityPolicy.Composite(color, surface, opacity / 255d);
        var text = ThemeReadabilityPolicy.Ensure(outline ? color : 0xFFFFFF, new[] { fill });
        var border = ThemeReadabilityPolicy.Ensure(color, new[] { surface }, 3);
        return new(fill, text, border);
    }
}
