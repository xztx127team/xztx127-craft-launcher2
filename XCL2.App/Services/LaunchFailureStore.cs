using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

/// <summary>One small launcher-owned incident record per instance; no game-data traversal.</summary>
internal sealed class LaunchFailureStore(string directory)
{
    internal sealed record Incident(DateTime StartedUtc, DateTime EndedUtc, int? ExitCode, string Category);
    private static readonly object Gate = new();

    private string RecordPath(string minecraftDirectory, string versionId)
    {
        var root = Path.GetFullPath(minecraftDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) root = root.ToUpperInvariant();
        // Hash the instance identity, never its files or player content.
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root + "\n" + versionId)));
        return Path.Combine(directory, key + ".json");
    }

    internal Incident? Read(string root, string versionId)
    {
        lock (Gate)
        {
            var path = RecordPath(root, versionId);
            try
            {
                ArchiveImportSafety.CheckLinks(path);
                if (!File.Exists(path) || new FileInfo(path).Length > 4096) return null;
                return JsonSerializer.Deserialize<Incident>(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return null; }
        }
    }

    internal void Record(string root, string versionId, Incident incident)
    {
        lock (Gate)
        {
            var previous = Read(root, versionId);
            if (previous != null && previous.StartedUtc > incident.StartedUtc) return;
            var path = RecordPath(root, versionId);
            ArchiveImportSafety.CheckLinks(path);
            Directory.CreateDirectory(directory);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temporary, JsonSerializer.Serialize(incident)); File.Move(temporary, path, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    internal void Clear(string root, string versionId, DateTime notNewerThan)
    {
        lock (Gate)
        {
            var record = Read(root, versionId);
            if (record == null || record.StartedUtc > notNewerThan) return;
            var path = RecordPath(root, versionId);
            ArchiveImportSafety.CheckLinks(path);
            File.Delete(path);
        }
    }
}
