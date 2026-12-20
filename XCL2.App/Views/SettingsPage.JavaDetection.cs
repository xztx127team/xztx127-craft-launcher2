using System.IO;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private sealed record JavaRefreshResult(int Added, int Refreshed, int Missing, int Detected);
    private sealed record JavaRegistrationSnapshot(string Id, string Path, string Name, int? MajorVersion);

    private async Task<JavaRefreshResult?> RefreshDetectedJavaAsync(CancellationToken cancellation)
    {
        var config = _owner.ConfigService.Config;
        var originals = config.InstalledJavas.Select(entry => new JavaRegistrationSnapshot(
            entry.Id, entry.JavawPath, entry.Name, entry.MajorVersion)).ToArray();
        var discovered = await Task.Run(async () =>
        {
            var candidates = await new JavaService().QuickDetectJavaAsync(cancellation,
                originals.Select(entry => entry.Path).ToArray()).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            // Probe detached records: discovery and stale-path checks may touch slow or
            // disconnected drives, but the live configuration always stays on the UI thread.
            var refreshed = originals.Select(entry => new InstalledJava
            {
                Id = entry.Id, JavawPath = entry.Path, Name = entry.Name, MajorVersion = entry.MajorVersion
            }).ToArray();
            var missing = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in refreshed)
            {
                cancellation.ThrowIfCancellationRequested();
                if (JavaEnvironmentPaths.ResolveExecutable(entry.JavawPath) == null) missing.Add(entry.Id);
            }
            JavaRegistrationRefreshPolicy.RefreshExisting(refreshed,
                candidates.Select(candidate => (candidate.JavawPath, candidate.Version)), File.Exists);
            var resolved = candidates.Select(candidate => (
                Path: JavaEnvironmentPaths.ResolveExecutable(candidate.JavawPath) ?? candidate.JavawPath,
                Major: JavaVersionOutputPolicy.ParseMajorValue(candidate.Version))).ToArray();
            cancellation.ThrowIfCancellationRequested();
            return (Entries: refreshed, Candidates: resolved, Missing: missing);
        }, cancellation);
        if (!IsLoaded || cancellation.IsCancellationRequested || !ReferenceEquals(config, _owner.ConfigService.Config)) return null;

        var updated = 0;
        var missingCount = 0;
        for (var index = 0; index < originals.Length; index++)
        {
            var before = originals[index];
            var entry = config.InstalledJavas.FirstOrDefault(item => item.Id == before.Id);
            // A user may edit or remove an entry while discovery is running. Do not
            // resurrect it or overwrite newer metadata with the older probe result.
            if (entry == null || !string.Equals(entry.JavawPath, before.Path, StringComparison.OrdinalIgnoreCase)) continue;
            if (discovered.Missing.Contains(entry.Id)) missingCount++;
            if (entry.MajorVersion != before.MajorVersion) continue;
            var next = discovered.Entries[index];
            if (entry.MajorVersion == next.MajorVersion) continue;
            entry.MajorVersion = next.MajorVersion;
            if (entry.Name == before.Name) entry.Name = next.Name;
            updated++;
        }
        var existingPaths = config.InstalledJavas.Select(entry => JavaEnvironmentPaths.RuntimeKey(entry.JavawPath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removedPaths = originals.Where(before => !config.InstalledJavas.Any(entry => entry.Id == before.Id &&
                string.Equals(entry.JavawPath, before.Path, StringComparison.OrdinalIgnoreCase)))
            .Select(before => JavaEnvironmentPaths.RuntimeKey(before.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var candidate in discovered.Candidates)
        {
            var key = JavaEnvironmentPaths.RuntimeKey(candidate.Path);
            if (removedPaths.Contains(key) || !existingPaths.Add(key)) continue;
            _owner.ConfigService.RegisterResolvedJava(candidate.Path, candidate.Major, "Detected");
            added++;
        }
        return new JavaRefreshResult(added, updated, missingCount, discovered.Candidates.Length);
    }
}
