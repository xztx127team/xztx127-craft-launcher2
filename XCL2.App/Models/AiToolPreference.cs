namespace XCL2.App.Models;

public enum AiToolDescriptionMode { Default, Index, Full }

public sealed record AiToolPreference
{
    public bool Enabled { get; set; } = true;
    public AiToolDescriptionMode DescriptionMode { get; set; }
}
