using System.IO;
using XCL2.App.Views;

namespace XCL2.App.Services.Worlds;

internal static class WorldRunningState
{
    internal static async Task<bool> IsRunningAsync(MainWindow owner, string directory)
    {
        await owner.ProcessManager.RefreshAsync();
        var full = Path.GetFullPath(directory);
        return owner.ServerInstanceService.Instances.Any(server =>
        {
            if (!owner.ServerProcessManager.IsRunning(server.Id)) return false;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(server.Directory));
            return full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }) || ScheduledSaveBackupService.IsWorldRunning(owner, full);
    }
}
