namespace XCL2.App.Models;

/// <summary>Null follows the bulk setting (global) or the global folder setting (instance).</summary>
public sealed class InstanceDirectoryIsolationOverrides
{
    public bool? Mods { get; set; }
    public bool? Saves { get; set; }
    public bool? ResourcePacks { get; set; }
    public bool? ShaderPacks { get; set; }
    public bool? Config { get; set; }
    public InstanceDirectoryIsolationOverrides Copy() => new() { Mods = Mods, Saves = Saves, ResourcePacks = ResourcePacks, ShaderPacks = ShaderPacks, Config = Config };
    public bool? For(string name) => name switch
    {
        "mods" => Mods, "saves" => Saves, "resourcepacks" => ResourcePacks,
        "shaderpacks" => ShaderPacks, "config" => Config,
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };
}

public partial class AppConfig
{
    public InstanceDirectoryIsolationOverrides InstanceDirectoryIsolationDefaults { get; set; } = new();
    /// <summary>Save directory basename; null/empty disables global quick play.</summary>
    public string? DefaultAutoJoinWorldName { get; set; }
}
