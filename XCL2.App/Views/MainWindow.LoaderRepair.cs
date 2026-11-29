using System.IO;
using System.Text.Json;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    // Detect only. A customized/flattened loader must never trigger an unrequested repair before the user chooses.
    private async Task<string?> GetLegacyLoaderIntegrityIssueAsync(GameFolder folder, string versionId,
        CancellationToken cancellationToken, string? architecture)
    {
        try
        {
            var needsRepair = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var inheritance = VersionInheritanceResolver.Load(folder.Path, versionId, FolderService.ResolveVersionJson, architecture);
                return inheritance.Layers.Any(layer => ClientLoaderInstallService.NeedsStandaloneProfileRepair(folder.Path, layer.VersionId));
            }, cancellationToken);
            return needsRepair ? XCL2.App.Services.Loc.T("Str_Legacy_fec0278842424b3b", "加载器元数据可能省略原版依赖；自定义实例也可能有意采用该结构，未据此判定缺失或要求补全。") : null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        { return XCL2.App.Services.Loc.F("Str_Legacy_1a6fa338437810ab", "加载器元数据检查未完成：{0}", (error.Message)); }
    }
}
