using System.Diagnostics;
using System.IO;

namespace XCL2.App.Services;

/// <summary>CMD is used only for an explicitly configured command or selected batch file.</summary>
internal static class WindowsCommandLaunch
{
    internal const string ScriptVariable = "XCL2_SELECTED_LAUNCH_SCRIPT";

    internal static string UserCommandArguments(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        if (command.Contains('\0')) throw new ArgumentException(Loc.T("Str_Launch_CommandNullCharacter", "启动命令不能包含空字符。"), nameof(command));
        // CMD has its own /S /C grammar; CRT ArgumentList quoting would change it.
        // The outer pair is stripped by /S, preserving a quoted executable and all
        // intentionally configured operators. /D disables registry AutoRun hooks.
        return "/d /v:off /s /c \"" + command + "\"";
    }

    internal static ProcessStartInfo UserCommand(string command, string directory)
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (!Path.IsPathFullyQualified(system))
            throw new PlatformNotSupportedException(Loc.T("Str_Launch_CommandRequiresWindows", "启动命令需要 Windows 系统命令解释器。"));
        return new ProcessStartInfo(Path.Combine(system, "cmd.exe"))
        {
            Arguments = UserCommandArguments(command), WorkingDirectory = Path.GetFullPath(directory),
            UseShellExecute = false, CreateNoWindow = true
        };
    }

    internal static ProcessStartInfo BatchFile(string path, string directory)
    {
        var start = UserCommand("\"%" + ScriptVariable + "%\"", directory);
        SetBatchFile(start, path);
        return start;
    }

    internal static void SetBatchFile(ProcessStartInfo start, string path)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) || path.Contains('"'))
            throw new ArgumentException(Loc.T("Str_Launch_InvalidScriptPath", "启动脚本路径无效。"), nameof(path));
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".bat", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(Loc.T("Str_Launch_BatchScriptRequired", "Windows 服务端启动脚本必须是 .bat 或 .cmd 文件。"), nameof(path));
        // The path is expanded once, inside quotes; literal percent signs in its
        // value are not reparsed, and /V:OFF preserves exclamation marks.
        start.Environment[ScriptVariable] = Path.GetFullPath(path);
    }
}
