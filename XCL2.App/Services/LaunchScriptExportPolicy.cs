using System.IO;
using System.Text;

namespace XCL2.App.Services;

/// <summary>A complete, editable BAT with a PowerShell payload: game arguments never pass through CMD.</summary>
internal static class LaunchScriptExportPolicy
{
    internal const string OwnershipMarker = "rem XCL2 managed launch script v2";
    private const string PayloadMarker = "# XCL2-POWERSHELL-BEGIN";

    internal static string Offline(string java, string directory, IReadOnlyList<string> args, bool highPerformanceGpu)
        => Runnable(java, directory, args, highPerformanceGpu);

    internal static string Runnable(string java, string directory, IReadOnlyList<string> args, bool highPerformanceGpu,
        IReadOnlyDictionary<string, string?>? environment = null, string? preLaunchCommand = null)
    {
        // CMD reads only this short bootstrap; long classpaths and argument metacharacters
        // stay in the PowerShell data literals below, beyond the batch's unconditional exit.
        var lines = new List<string>
        {
            "@echo off", OwnershipMarker, "setlocal DisableDelayedExpansion",
            "\"%SystemRoot%\\System32\\chcp.com\" 65001 >nul",
            "set \"XCL2_LAUNCH_SCRIPT_FILE=%~f0\"",
            "\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoLogo -NoProfile -NonInteractive -Command \"$ErrorActionPreference='Stop'; try { $s=[IO.File]::ReadAllText($env:XCL2_LAUNCH_SCRIPT_FILE,[Text.Encoding]::UTF8); $m=([string][char]10)+'" + PayloadMarker + "'+[char]13+[char]10; $i=$s.IndexOf($m,[StringComparison]::Ordinal); if ($i -lt 0) { throw 'Launch script payload missing' }; & ([ScriptBlock]::Create($s.Substring($i+$m.Length))) } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }\"",
            "set \"XCL2_LAUNCH_EXIT_CODE=%ERRORLEVEL%\"", "pause", "exit /b %XCL2_LAUNCH_EXIT_CODE%", "",
            PayloadMarker,
            "# 双击运行；此处保存实际 Java、工作目录和完整参数。账号会话到期后重新启动游戏更新脚本。",
            "# 使用独立 Java 进程，不执行文件补全。",
            "$ErrorActionPreference = 'Stop'",
            "$java = " + Literal(java), "$gameDirectory = " + Literal(directory),
            "$gameArguments = @("
        };
        foreach (var arg in args) lines.Add("    " + Literal(arg));
        lines.Add(")");
        // ProcessStartInfo.Arguments follows Windows native quoting. PowerShell's
        // own native invocation loses empty/quoted arguments on older versions.
        lines.AddRange(new[]
        {
            "function Quote-NativeArgument([string]$value) {",
            "    $b = New-Object Text.StringBuilder",
            "    [void]$b.Append([char]34); $slashes = 0",
            "    foreach ($c in $value.ToCharArray()) {",
            "        if ($c -eq [char]92) { $slashes++; continue }",
            "        if ($c -eq [char]34) { [void]$b.Append([char]92, (2 * $slashes + 1)) }",
            "        else { [void]$b.Append([char]92, $slashes) }",
            "        [void]$b.Append($c); $slashes = 0",
            "    }",
            "    [void]$b.Append([char]92, (2 * $slashes)); [void]$b.Append([char]34)",
            "    return $b.ToString()",
            "}",
            "$start = New-Object Diagnostics.ProcessStartInfo",
            "$start.FileName = $java", "$start.WorkingDirectory = $gameDirectory",
            "$start.UseShellExecute = $false",
            "$start.Arguments = (($gameArguments | ForEach-Object { Quote-NativeArgument $_ }) -join ' ')"
        });
        if (environment != null)
            foreach (var variable in environment.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(variable.Key) || variable.Key.Contains('='))
                    throw new InvalidDataException("启动环境变量名称无效。");
                lines.Add(variable.Value == null
                    ? "[void]$start.EnvironmentVariables.Remove(" + Literal(variable.Key) + ")"
                    : "$start.EnvironmentVariables[" + Literal(variable.Key) + "] = " + Literal(variable.Value));
            }
        var nativeDirectories = GraphicsNativeLibraryPolicy.DependencyDirectories(args);
        if (nativeDirectories.Count > 0)
            lines.Add("$start.EnvironmentVariables['PATH'] = " + Literal(string.Join(';', nativeDirectories) + ";") + " + $start.EnvironmentVariables['PATH']");
        if (highPerformanceGpu) lines.Add("$start.EnvironmentVariables['SHIM_MCCOMPAT'] = '0x800000001'");
        if (!string.IsNullOrWhiteSpace(preLaunchCommand))
        {
            lines.AddRange(new[]
            {
                "$before = New-Object Diagnostics.ProcessStartInfo",
                "$before.FileName = [IO.Path]::Combine([Environment]::GetFolderPath([Environment+SpecialFolder]::System), 'cmd.exe')",
                "$before.Arguments = " + Literal(WindowsCommandLaunch.UserCommandArguments(preLaunchCommand)),
                "$before.WorkingDirectory = $gameDirectory; $before.UseShellExecute = $false",
                "try { $p = [Diagnostics.Process]::Start($before); if ($p) { [void]$p.WaitForExit(10000); $p.Dispose() } } catch { [Console]::Error.WriteLine($_.Exception.Message) }"
            });
        }
        lines.AddRange(new[]
        {
            "$game = [Diagnostics.Process]::Start($start)",
            "if ($null -eq $game) { throw 'Java process was not started' }",
            "$game.WaitForExit(); $code = $game.ExitCode; $game.Dispose(); exit $code", ""
        });
        return string.Join("\r\n", lines);
    }

    internal static string Literal(string value)
    {
        if (value == null || value.Any(char.IsControl))
            throw new InvalidDataException("启动脚本参数含换行或控制字符，不能保存为可执行脚本。");
        var literal = new StringBuilder("'");
        foreach (var character in value)
        {
            literal.Append(character);
            // Windows PowerShell also treats typographic single quotes as delimiters.
            if (character is '\'' or '\u2018' or '\u2019' or '\u201a' or '\u201b') literal.Append(character);
        }
        return literal.Append('\'').ToString();
    }

    internal static void Write(string path, string script) =>
        ArchiveImportSafety.ExportAtomically(path, temporary =>
            File.WriteAllText(temporary, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)));
}
