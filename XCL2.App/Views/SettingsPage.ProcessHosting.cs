using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private void GameProcessModeSaved(object? sender, EventArgs e)
    {
        // Discarding a separate page draft must not undo this explicitly committed choice.
        // The process editor is excluded from the page fingerprint and owns its own save.
        if (_preAutoSaveSnapshotJson == null) return;
        var snapshot = JsonSerializer.Deserialize<AppConfig>(_preAutoSaveSnapshotJson);
        if (snapshot == null) return;
        snapshot.GameProcessMode = _owner.ConfigService.Config.GameProcessMode;
        _preAutoSaveSnapshotJson = JsonSerializer.Serialize(snapshot);
    }
}
