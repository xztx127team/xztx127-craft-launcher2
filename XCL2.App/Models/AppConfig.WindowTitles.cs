using XCL2.App.Services;

namespace XCL2.App.Models;

public partial class AppConfig
{
    private string _launcherWindowTitle = "";
    private string _gameWindowTitle = "";

    /// <summary>Plain launcher caption. Empty restores the localized default caption.</summary>
    public string LauncherWindowTitle
    {
        get => _launcherWindowTitle;
        set => _launcherWindowTitle = WindowTitlePolicy.Normalize(value);
    }

    /// <summary>Owned Minecraft render-window caption; supports {version} and {account}. Empty restores the game's caption.</summary>
    public string GameWindowTitle
    {
        get => _gameWindowTitle;
        set => _gameWindowTitle = WindowTitlePolicy.Normalize(value);
    }
}
