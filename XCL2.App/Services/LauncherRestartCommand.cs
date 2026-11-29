using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace XCL2.App.Services;

/// <summary>Build a restart without replaying the original launch/import/download action.</summary>
internal static class LauncherRestartCommand
{
    internal static ProcessStartInfo Create(string executable, string? entryAssembly, string baseDirectory,
        bool guestSession, int currentProcessId)
    {
        if (currentProcessId <= 0) throw new ArgumentOutOfRangeException(nameof(currentProcessId));
        var start = CreateInvocation(executable, entryAssembly, baseDirectory, Array.Empty<string>());
        if (guestSession) start.ArgumentList.Add("--guest-session");
        start.ArgumentList.Add("--wait-pid");
        start.ArgumentList.Add(currentProcessId.ToString(CultureInfo.InvariantCulture));
        return start;
    }

    internal static ProcessStartInfo CreateInvocation(string executable, string? entryAssembly, string baseDirectory,
        IEnumerable<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = baseDirectory };
        if (IsDotnetHost(executable))
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entryAssembly);
            // ArgumentList preserves spaces, Unicode and literal shell characters without quoting or a shell.
            start.ArgumentList.Add(entryAssembly);
        }
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    internal static bool IsDotnetHost(string executable) =>
        string.Equals(Path.GetFileNameWithoutExtension(executable.Replace('\\', '/')), "dotnet", StringComparison.OrdinalIgnoreCase);
}
