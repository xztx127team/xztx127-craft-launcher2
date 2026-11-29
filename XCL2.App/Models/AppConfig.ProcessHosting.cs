namespace XCL2.App.Models;

public enum GameProcessMode { Detached = 0, InProcessJvm = 1 }

public sealed partial class AppConfig
{
    /// <summary>Default Java subprocess survives launcher exit. JNI hosting is an explicit experimental choice.</summary>
    public GameProcessMode GameProcessMode { get; set; } = GameProcessMode.Detached;
}
