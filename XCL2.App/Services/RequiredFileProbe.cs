using System.IO;
using System.IO.Compression;

namespace XCL2.App.Services;

/// <summary>Metadata-only checks of explicitly declared game files. Never walks user data.</summary>
internal static class RequiredFileProbe
{
    internal static bool IsUsable(string path, long expectedSize = 0, bool inspectArchive = false)
    {
        try
        {
            ArchiveImportSafety.CheckLinks(path);
            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0 || expectedSize > 0 && file.Length != expectedSize) return false;
            if (!inspectArchive) return true;
            // Reading the ZIP directory is bounded by the archive metadata. No entry
            // inflation and no per-file digest during launch or missing-file repair.
            using var archive = ZipFile.OpenRead(path);
            return archive.Entries.Count is > 0 and <= ArchiveImportSafety.MaximumEntries;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (InvalidDataException) { return false; }
        // Permission/sharing errors are unknown, not proof that a file is missing.
    }
}
