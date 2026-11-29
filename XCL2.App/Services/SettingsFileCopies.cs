using System.IO;

namespace XCL2.App.Services;

internal static class SettingsFileCopies
{
    internal static IEnumerable<string> Candidates(string primary, string mirror) =>
        new[] { primary, mirror, primary + ".bak", mirror + ".bak" }.Distinct(StringComparer.OrdinalIgnoreCase);

    internal static void Save(string primary, string mirror, string json, Func<string, bool> isValid)
    {
        if (!isValid(json)) throw new InvalidDataException("Invalid settings.");
        ConfigMergeStore.UnderLock(primary, () =>
        {
            WriteCopy(primary, json, isValid);
            try { WriteCopy(mirror, json, isValid); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ErrorPresenter.LogFallback($"更新本目录设置副本失败：{mirror}", ex);
            }
            return true;
        });
    }

    internal static void WriteCopy(string path, string content, Func<string, bool> isValid)
    {
        var previous = File.Exists(path) ? File.ReadAllText(path) : null;
        ConfigMergeStore.WriteWithBackup(path, content, previous != null && isValid(previous) ? previous : null, null, isValid);
    }
}
