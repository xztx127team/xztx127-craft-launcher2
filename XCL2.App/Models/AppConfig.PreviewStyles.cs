using System.Text.Json;
using System.Text.Json.Serialization;

namespace XCL2.App.Models;

// Persisted values 0, 1 and 3 retain their original meaning. Value 2 belonged to a retired preset.
[JsonConverter(typeof(PreviewBrandStyleConverter))]
public enum PreviewBrandStyle { Ordinary = 0, Microsoft = 1, Apple = 3 }

public sealed class PreviewBrandStyleConverter : JsonConverter<PreviewBrandStyle>
{
    public override PreviewBrandStyle Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int number))
            return number switch { 1 => PreviewBrandStyle.Microsoft, 3 => PreviewBrandStyle.Apple, _ => PreviewBrandStyle.Ordinary };
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse<PreviewBrandStyle>(reader.GetString(), true, out var style)
            && Enum.IsDefined(style)) return style;
        reader.Skip();
        return PreviewBrandStyle.Ordinary;
    }

    public override void Write(Utf8JsonWriter writer, PreviewBrandStyle value, JsonSerializerOptions options)
        => writer.WriteNumberValue(Enum.IsDefined(value) ? (int)value : 0);
}

public enum PreviewCardElevation { Flat, Soft, Raised }
public enum PreviewPageTransition { FollowStyle, Fade, Slide, Rise, None }

/// <summary>Appearance only. Brand-inspired themes are not native operating-system shells.</summary>
public sealed class PreviewStylePreferences
{
    public PreviewBrandStyle Brand { get; set; } = PreviewBrandStyle.Ordinary;
    public bool RoundedCards { get; set; } = true;
    public int CardCornerRadius { get; set; } // Zero uses the active style's preset.
    public PreviewCardElevation CardElevation { get; set; } = PreviewCardElevation.Soft;
    public bool Glass { get; set; }
    public bool Waterdrop { get; set; }
    public bool DynamicIsland { get; set; }
    public PreviewPageTransition PageTransition { get; set; } = PreviewPageTransition.FollowStyle;
    public int PageTransitionSpeedPercent { get; set; } = 100;
    public int PageTransitionDistancePercent { get; set; } = 100;
    public bool AnimateExpansion { get; set; } = true;
    public bool ShowPraise { get; set; } = true;
    public bool ShowTeasing { get; set; } = true;
    public int SurfaceOpacityPercent { get; set; } = 92;
    public PreviewStylePreferences Copy() => (PreviewStylePreferences)MemberwiseClone();
}

public partial class AppConfig
{
    public PreviewStylePreferences PreviewStyle { get; set; } = new();
    /// <summary>Saved customizations for each named preview style. PreviewStyle remains the active selection.</summary>
    public Dictionary<string, PreviewStylePreferences> PreviewStyleProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
