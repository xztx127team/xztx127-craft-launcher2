namespace XCL2.App.Models;

public partial class AppConfig
{
    public string? InstanceMigrationBackupDirectory { get; set; }
    public bool InstanceMigrationRequireDurableBackup { get; set; } = true;
    public bool InstanceMigrationCleanModsBeforeTest { get; set; } = true;
}
