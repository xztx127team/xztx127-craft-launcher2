namespace XCL2.App.Models;

public sealed partial class AppConfig
{
    private string _gameProcessPriority = "Normal";

    /// <summary>Applies to the next built-in standalone Minecraft client launch.</summary>
    public string GameProcessPriority
    {
        get => _gameProcessPriority;
        set => _gameProcessPriority = Services.GameProcessPriorityService.Normalize(value);
    }
}
