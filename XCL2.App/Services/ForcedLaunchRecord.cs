using System.IO;
using System.Text.Json;

namespace XCL2.App.Services;

/// <summary>Local-only evidence. Never includes accounts, access tokens, launch commands or raw manifests.</summary>
internal static class ForcedLaunchRecord
{
    // The user's continue choice does not depend on a writable diagnostics directory.
    internal static string? TryWrite(string reportDirectory, string minecraftDirectory, string versionId,
        string? architecture, IEnumerable<string> problems, IEnumerable<string> checkedPaths, string phase,
        Action<Exception>? onFailure = null)
    {
        try { return Write(reportDirectory, minecraftDirectory, versionId, architecture, problems, checkedPaths, phase); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            try { onFailure?.Invoke(error); } catch { }
            return null;
        }
    }

    internal static string Write(string reportDirectory, string minecraftDirectory, string versionId,
        string? architecture, IEnumerable<string> problems, IEnumerable<string> checkedPaths, string phase)
    {
        VersionInheritanceResolver.ValidateId(versionId);
        ArchiveImportSafety.CheckLinks(reportDirectory);
        Directory.CreateDirectory(reportDirectory);
        var path = Path.Combine(reportDirectory, "force-launch-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N") + ".json");
        var content = JsonSerializer.Serialize(new
        {
            SchemaVersion = 1, CreatedAt = DateTimeOffset.UtcNow, Phase = phase,
            MinecraftDirectory = Path.GetFullPath(minecraftDirectory), VersionId = versionId,
            JavaArchitecture = architecture ?? "unknown", Problems = problems.Select(problem => DiagnosticRedactionService.Sanitize(problem)).ToArray(),
            CheckedPaths = checkedPaths.Distinct().ToArray(),
            Scope = "Only this launch attempt; does not disable future checks or download dependencies."
        }, new JsonSerializerOptions { WriteIndented = true });
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        using (var writer = new StreamWriter(stream)) { writer.Write(content); writer.Flush(); stream.Flush(true); }
        return path;
    }
}
