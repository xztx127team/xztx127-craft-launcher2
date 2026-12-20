namespace XCL2.Preview;

public sealed record PreviewInstance(string Name, string Root, string Version, string Loader, bool Installed, bool Selected)
{
    public bool ActionEnabled { get; init; } = true;
    public bool HealthUnknown { get; init; }
    public string HealthSummary { get; init; } = "";
}
public sealed record PreviewCard(string Id, string Plugin, string Title, string Description, string Destination, string Accent);
public sealed record PreviewAppearance(string Title = "XCL2", string Accent = "#1BD96A", bool Compact = false);
