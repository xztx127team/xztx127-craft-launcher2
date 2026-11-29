using System.IO;

namespace XCL2.App.Services;

/// <summary>Windows PATH/JAVA_HOME values may contain quotes and expandable variables.</summary>
internal static class JavaEnvironmentPaths
{
    internal static string? SelectRuntime(IEnumerable<(string Path, int? Major, string? Architecture)> candidates,
        int requiredMajor, string requiredArchitecture)
        => candidates.Where(candidate => candidate.Major == requiredMajor && string.Equals(candidate.Architecture, requiredArchitecture, StringComparison.OrdinalIgnoreCase))
            .Select(candidate => candidate.Path).FirstOrDefault();

    internal static string ReadSearchPath()
    {
        var values = new List<string?> { Environment.GetEnvironmentVariable("PATH") };
        // A launcher already running does not inherit PATH changes made by a new
        // Java installer. Refresh also reads the current persisted Windows values.
        if (OperatingSystem.IsWindows())
        {
            foreach (var scope in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            {
                try { values.Add(Environment.GetEnvironmentVariable("PATH", scope)); }
                catch (System.Security.SecurityException) { }
            }
        }
        return string.Join(";", values.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    internal static string? NormalizeDirectory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = value.Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1];
        path = Environment.ExpandEnvironmentVariables(path).Trim();
        // Empty PATH entries mean the current directory to Windows. Do not execute
        // an arbitrary javaw.exe found there as a consequence of a doubled semicolon.
        if (path.Length == 0 || path.Any(char.IsControl) || path.Contains('"') || !Path.IsPathFullyQualified(path)) return null;
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    internal static string? ResolveCommandLinePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = value.Trim();
        if (path.Length > 1 && path[0] == '"' && path[^1] == '"') path = path[1..^1];
        if (path.Length == 0 || path.Contains('"') || path.Any(char.IsControl)) return null;
        try { return ResolveExecutable(Path.GetFullPath(Environment.ExpandEnvironmentVariables(path))); }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { return null; }
    }

    internal static string? ResolveExecutable(string? value, bool preferConsole = false)
    {
        var path = NormalizeDirectory(value);
        if (path == null) return null;
        if (Directory.Exists(path))
            return FindInDirectory(Path.Combine(path, "bin"), preferConsole) ?? FindInDirectory(path, preferConsole);
        var name = Path.GetFileName(path);
        if (name.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("java.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!preferConsole && File.Exists(path)) return path;
            return FindInDirectory(Path.GetDirectoryName(path)!, preferConsole);
        }
        // Explicit custom launchers may have been registered under a different .exe name.
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
    }

    internal static string RuntimeKey(string path)
    {
        var executable = ResolveExecutable(path) ?? path;
        // GUI and console launchers in the same bin represent one installation.
        if (string.Equals(Path.GetFileName(executable), "java.exe", StringComparison.OrdinalIgnoreCase) &&
            Path.GetDirectoryName(executable) is { Length: > 0 } directory)
            return FindInDirectory(directory) ?? executable;
        return executable;
    }

    internal static string? FindInDirectory(string directory, bool preferConsole = false)
    {
        var console = Path.Combine(directory, "java.exe");
        var gui = Path.Combine(directory, "javaw.exe");
        var first = preferConsole ? console : gui;
        var second = preferConsole ? gui : console;
        return File.Exists(first) ? first : File.Exists(second) ? second : null;
    }

    internal static IEnumerable<string> FindExecutables(string? pathValue)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in (pathValue ?? "").Split(';'))
        {
            var directory = NormalizeDirectory(entry);
            if (directory == null) continue;
            var executable = FindInDirectory(directory);
            if (executable != null && seen.Add(executable)) yield return executable;
        }
    }
}
