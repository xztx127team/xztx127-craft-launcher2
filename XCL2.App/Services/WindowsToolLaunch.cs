using System.Diagnostics;
using System.IO;
using System.Text;

namespace XCL2.App.Services;

internal static class WindowsToolLaunch
{
    internal static ProcessStartInfo PowerShell(string script, bool elevated = false)
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (!Path.IsPathFullyQualified(system))
            throw new PlatformNotSupportedException("Windows PowerShell requires the Windows system directory.");
        var start = new ProcessStartInfo(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            WorkingDirectory = system,
            UseShellExecute = elevated
        };
        if (elevated)
        {
            start.Verb = "runas";
            start.WindowStyle = ProcessWindowStyle.Hidden;
        }
        foreach (var option in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand" })
            start.ArgumentList.Add(option);
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        return start;
    }

    // Only this fixed program is interpreted. Display text and paths travel as process data.
    private const string LogViewerScript = """
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        $Host.UI.RawUI.WindowTitle = $env:XCL2_LOG_TITLE
        Get-Content -LiteralPath $env:XCL2_LOG_FILE -Wait -Tail ([int]$env:XCL2_LOG_LINES) -Encoding UTF8
        """;

    internal static ProcessStartInfo LogViewer(string title, string path, int lines)
    {
        var start = PowerShell(LogViewerScript);
        SetLogViewerData(start, title, path, lines);
        return start;
    }

    internal static void SetLogViewerData(ProcessStartInfo start, string title, string path, int lines)
    {
        start.Environment["XCL2_LOG_TITLE"] = string.Concat(title.Where(c => !char.IsControl(c)).Take(240));
        start.Environment["XCL2_LOG_FILE"] = Path.GetFullPath(path);
        start.Environment["XCL2_LOG_LINES"] = Math.Clamp(lines, 1, 2000).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
