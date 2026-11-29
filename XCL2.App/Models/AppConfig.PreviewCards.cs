namespace XCL2.App.Models;

/// <summary>Horizontal coordinates are fractions of the board width. Vertical dimensions use
/// WPF device-independent pixels, so changing monitor DPI does not change the saved layout.</summary>
public sealed record PreviewCardBounds(double Left, double Top, double Width, double Height, int? NarrowOrder = null,
    bool HasGeometry = true, double? NarrowHeight = null);

public partial class AppConfig
{
    public Dictionary<string, Dictionary<string, PreviewCardBounds>> PreviewCardLayouts { get; set; } = new();
}
