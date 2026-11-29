using System.IO;
using Microsoft.Win32;

namespace XCL2.App.Services;

internal static class JavaRuntimeDiscovery
{
    // Keep early candidates lazy. A registered runtime can satisfy a launch without enumerating other installations.
    internal static IEnumerable<string> Candidates(string runtimeDirectory, IEnumerable<string?> configured, CancellationToken token)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in Locations(runtimeDirectory, configured, token))
        {
            token.ThrowIfCancellationRequested();
            var executable = JavaEnvironmentPaths.ResolveExecutable(value);
            if (executable != null && seen.Add(JavaEnvironmentPaths.RuntimeKey(executable))) yield return executable;
        }
    }

    private static IEnumerable<string?> Locations(string runtime, IEnumerable<string?> configured, CancellationToken token)
    {
        foreach (var value in configured) yield return value;
        foreach (var location in Children(runtime)) yield return location;
        yield return Environment.GetEnvironmentVariable("JAVA_HOME");
        if (OperatingSystem.IsWindows())
        {
            foreach (var scope in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            {
                string? home = null;
                try { home = Environment.GetEnvironmentVariable("JAVA_HOME", scope); }
                catch (System.Security.SecurityException) { }
                yield return home;
            }
            foreach (var value in RegistryHomes()) yield return value;
        }

        foreach (var value in JavaEnvironmentPaths.FindExecutables(JavaEnvironmentPaths.ReadSearchPath())) yield return value;
        var programRoots = new[] { Environment.GetEnvironmentVariable("ProgramW6432"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) };
        var vendors = new[] { "Java", "Eclipse Adoptium", "Zulu", "Amazon Corretto", @"BellSoft\LibericaJDK", "Microsoft" };
        foreach (var root in programRoots.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (var vendor in vendors)
        {
            token.ThrowIfCancellationRequested();
            var dir = Path.Combine(root!, vendor);
            foreach (var child in Children(dir))
            {
                if (vendor == "Microsoft" && !Path.GetFileName(child).StartsWith("jdk", StringComparison.OrdinalIgnoreCase)) continue;
                yield return child;
                if (vendor == "Microsoft" && Path.GetFileName(child).Equals("jdk", StringComparison.OrdinalIgnoreCase))
                    foreach (var jdk in Children(child)) yield return jdk;
            }
        }

        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(roaming)) yield break;
        foreach (var relative in new[] { @".minecraft\runtime", @".hmcl\java", @"PCL\Java", @"PCL2\Java" })
        {
            var pending = new Queue<(string Path, int Depth)>();
            pending.Enqueue((Path.Combine(roaming, relative), 0));
            while (pending.TryDequeue(out var item))
            {
                token.ThrowIfCancellationRequested();
                var executable = JavaEnvironmentPaths.FindInDirectory(Path.Combine(item.Path, "bin"));
                if (executable != null) { yield return executable; continue; }
                if (item.Depth < 5)
                    foreach (var child in Children(item.Path)) pending.Enqueue((child, item.Depth + 1));
            }
        }
    }

    private static string[] Children(string directory)
    {
        try { return Directory.GetDirectories(directory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static List<string> RegistryHomes()
    {
        var result = new List<string>();
        string[] keys = [@"SOFTWARE\JavaSoft\JDK", @"SOFTWARE\JavaSoft\JRE",
            @"SOFTWARE\JavaSoft\Java Runtime Environment", @"SOFTWARE\JavaSoft\Java Development Kit",
            @"SOFTWARE\Azul Systems\Zulu", @"SOFTWARE\Amazon Corretto"];
        var views = Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Registry32 };
        foreach (var view in views)
        foreach (var hive in new[] { Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryHive.CurrentUser })
        foreach (var key in keys)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var vendor = root.OpenSubKey(key);
                if (vendor == null) continue;
                var versions = vendor.GetSubKeyNames().AsEnumerable();
                if (vendor.GetValue("CurrentVersion") is string current) versions = versions.Prepend(current);
                foreach (var version in versions.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    using var entry = vendor.OpenSubKey(version);
                    if ((entry?.GetValue("JavaHome") ?? entry?.GetValue("InstallDir")) is string home)
                        result.Add(home);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return result;
    }
}
