using System.IO;
using System.Runtime.CompilerServices;
using XCL2.App.Models;

namespace XCL2.App.Services;

public enum GameExitKind
{
    Normal,
    UserRequested,
    PossiblyManualClose,
    Crash
}

/// <param name="JvmIssues">本次退出里识别出的 JVM 启动参数错误（见 <see cref="JvmArgumentDiagnostics"/>）；没有则为 null。
/// 有值时 Kind 一定是 Crash：JVM 都没起来，游戏代码根本没跑。</param>
public sealed record GameExitAssessment(GameExitKind Kind, int ExitCode, string Evidence, bool LogLooksTruncated,
    IReadOnlyList<JvmArgIssue>? JvmIssues = null, bool SuspectedLogFailure = false);

/// <summary>
/// 对 Minecraft Java 进程退出做最保守的分类。核心目标不是“尽量多报崩溃”，而是避免把
/// 正常退出、启动器主动关闭、以及明显像是外部强制终止后留下半截日志的情况误写成崩溃。
/// </summary>
public static class GameExitClassifier
{
    private sealed class InGameReport { internal string Evidence = ""; }
    private static readonly ConditionalWeakTable<GameProcessInfo, InGameReport> InGameReports = new();
    private static readonly string[] ReportMarkers =
    {
        "---- Minecraft Crash Report ----", "Crash report saved to", "This crash report has been saved to"
    };

    /// <summary>Keep a confirmed in-game report before the player dismisses the crash screen and exits normally.</summary>
    public static bool ObserveInGameCrash(GameProcessInfo info)
    {
        var output = GameLogDiagnostics.WithoutChatLines(info.GetOutputSnapshot());
        var latest = TryReadLatestLog(info.GameDir, info.StartedAt, info.ExitedAt ?? DateTime.Now, out _);
        var evidence = output + "\n" + latest;
        var artifact = ReadRecentCrashArtifact(info);
        if (artifact == null && !ContainsAny(evidence, ReportMarkers)) return false;
        var state = InGameReports.GetValue(info, _ => new InGameReport());
        lock (state)
        {
            if (!string.IsNullOrEmpty(state.Evidence)) return false;
            // Bound retained memory even when console buffers are configured to be very large.
            state.Evidence = (evidence.Length > 524288 ? evidence[^524288..] : evidence) + "\n" + artifact;
            return true;
        }
    }

    public static string GetObservedInGameCrash(GameProcessInfo info)
    {
        if (!InGameReports.TryGetValue(info, out var state)) return "";
        lock (state) return state.Evidence;
    }

    /// <summary>硬证据：出现就基本可以确定是真的崩溃/JVM 致命错误，正常运行的日志里不会有。</summary>
    private static readonly string[] HardCrashMarkers =
    {
        "Crash report saved to",
        "A fatal error has been detected by the Java Runtime Environment",
        "EXCEPTION_ACCESS_VIOLATION",
        "OutOfMemoryError",
        "Could not create the Java Virtual Machine",
        "Could not reserve enough space for object heap"
    };

    /// <summary>软证据：这些字样在<b>正常运行</b>的日志里也经常出现（Mod 的告警栈、可选原生库加载失败、
    /// 无害的 GLFW/OpenGL 提示……），单独出现不能说明这次退出是崩溃。只有它们出现在日志<b>末尾</b>、
    /// 且没有正常关闭的收尾记录时，才当作崩溃证据。</summary>
    private static readonly string[] SoftCrashMarkers =
    {
        "Exception in thread",
        "Caused by:",
        "/FATAL]",
        " FATAL ",
        "GLFW error",
        "OpenGL error",
        "org.lwjgl.LWJGLException",
        "java.lang.UnsatisfiedLinkError"
    };

    /// <summary>软证据只看日志末尾这么多字符：真正的崩溃异常栈总是紧挨着日志结尾，
    /// 而游戏中途打印的、后来被正常运行淹没的告警离结尾很远。</summary>
    private const int SoftEvidenceTailChars = 6000;

    /// <summary>被外部/控制台终止时 Windows 给出的退出码（Ctrl+C / 关闭控制台 / 会话注销等），
    /// 不是游戏自己崩溃：0xC000013A STATUS_CONTROL_C_EXIT、Unix 风格的 130(SIGINT)/143(SIGTERM)。</summary>
    private static readonly int[] ExternalTerminationExitCodes = { unchecked((int)0xC000013A), 130, 143 };

    private static readonly string[] NormalShutdownMarkers =
    {
        "/INFO]: Stopping!",            // 1.14+ 是 [Render thread/INFO]，1.13 及更早是 [Client thread/INFO]
        "Stopping server",
        "Saving worlds",
        "Saving players",
        "Sound engine shut down",
        "Client shutdown"
    };

    /// <param name="exitCodeKnown">是否真的读到了进程退出码。读不到（句柄已失效等）时调用方传 false：
    /// 此时拿到的退出码只是占位值，不能把它当成"非 0 退出"去判崩溃。</param>
    public static GameExitAssessment Assess(GameProcessInfo info, int exitCode, bool exitCodeKnown = true)
    {
        // A player closing an already displayed crash screen must not erase its report.
        ObserveInGameCrash(info);
        var observedReport = GetObservedInGameCrash(info);
        if (info.UserRequestedClose && string.IsNullOrEmpty(observedReport))
            return new(GameExitKind.UserRequested, exitCode, "", false);

        var output = GameLogDiagnostics.WithoutChatLines(info.GetOutputSnapshot());

        // JVM 启动参数错误：只看进程自己的控制台输出——这类错误发生在游戏代码运行之前，
        // 磁盘上的 latest.log 只可能是上一局遗留的，拿它来判断会张冠李戴。
        // 命中时直接定为崩溃并带上具体原因，不再走下面“半截日志=可能手动关闭”之类的推断。
        var jvmIssues = JvmArgumentDiagnostics.Detect(output);
        if (jvmIssues.Count > 0)
            return new(GameExitKind.Crash, exitCode, output, false, jvmIssues);

        // latest.log 只在"是这次运行写的"时才算证据：游戏没来得及写日志就退出时，
        // 磁盘上留着的是<b>上一局</b>的 latest.log（里面完全可能有旧的异常栈），拿它判这一局会误报崩溃。
        var latest = TryReadLatestLog(info.GameDir, info.StartedAt, info.ExitedAt ?? DateTime.Now, out var latestEndsMidLine);
        var evidence = string.Join("\n", new[] { output, latest ?? "", observedReport }.Where(s => !string.IsNullOrWhiteSpace(s)));

        var hasCrashArtifact = !string.IsNullOrEmpty(observedReport);
        var hasHardCrashEvidence = hasCrashArtifact || ContainsAny(evidence, HardCrashMarkers);

        // 日志/控制台末尾是否有正常关闭的收尾记录（Stopping! / Saving worlds …）。
        var tail = evidence.Length > SoftEvidenceTailChars ? evidence[^SoftEvidenceTailChars..] : evidence;
        var hasNormalShutdown = ContainsAny(tail, NormalShutdownMarkers);

        // 可恢复的模组异常（包括被捕获的内存错误）也会出现硬关键字；明确正常收尾且返回0时，
        // 没有本次崩溃产物就保留正常退出，不能把曾经打印过异常等同于最终崩溃。
        if (exitCodeKnown && exitCode == 0 && hasNormalShutdown && !hasCrashArtifact)
            return new(GameExitKind.Normal, exitCode, evidence, false);

        // 有明确的正常关服/保存世界收尾，而且没有硬崩溃证据时，按正常退出处理——
        // 即使日志里别处有 Mod 的 Caused by / GLFW 提示这类软字样，也不能因此叫“崩溃”。
        // 这覆盖少数 Mod/Wrapper 会在正常退出时返回非 0 的情况。
        if (!hasHardCrashEvidence && hasNormalShutdown)
            return new(GameExitKind.Normal, exitCode, evidence, false);

        // 软证据：只看末尾，并且 OpenGL 诊断也只在没有正常收尾时才算。
        var hasTerminalGlFailure = !hasNormalShutdown && OpenGlTroubleshooter.IsOpenGlFailure(tail);
        var hasSoftCrashEvidence = ContainsAny(tail, SoftCrashMarkers) || hasTerminalGlFailure;
        // 某些旧版/包装器即使因错误退出也返回0；分别检查控制台和磁盘日志，避免重复计数。
        var hasErrorBurst = !hasNormalShutdown &&
            (GameLogDiagnostics.HasTerminalErrorBurst(output) || GameLogDiagnostics.HasTerminalErrorBurst(latest ?? ""));
        var hasStrongCrashEvidence = hasHardCrashEvidence || hasSoftCrashEvidence || hasErrorBurst;
        if (exitCodeKnown && exitCode == 0 && !hasHardCrashEvidence && !hasErrorBurst && !hasTerminalGlFailure)
            return new(GameExitKind.Normal, exitCode, evidence, false);
        if (hasErrorBurst && !hasHardCrashEvidence)
            return new(GameExitKind.Crash, exitCode, evidence, latestEndsMidLine, SuspectedLogFailure: true);

        // 被 Ctrl+C / 关闭控制台 / 会话注销等外部方式终止：不是游戏自己崩溃。
        if (exitCodeKnown && !hasStrongCrashEvidence && ExternalTerminationExitCodes.Contains(exitCode))
            return new(GameExitKind.Normal, exitCode, evidence, false);

        // 没读到真实退出码、又没有任何崩溃证据：不能凭一个占位值判崩溃。
        if (!exitCodeKnown && !hasStrongCrashEvidence)
            return new(GameExitKind.Normal, exitCode, evidence, false);

        // latest.log 最后一行没有换行，通常意味着进程在日志框架来得及收尾前被外部结束。
        // 如果同时没有 crash-report/hs_err/FATAL/异常栈等明确证据，就不要武断地叫“游戏崩溃”。
        if (latestEndsMidLine && !hasStrongCrashEvidence)
            return new(GameExitKind.PossiblyManualClose, exitCode, evidence, true);

        return new(GameExitKind.Crash, exitCode, evidence, latestEndsMidLine);
    }

    private static bool ContainsAny(string text, string[] markers)
        => !string.IsNullOrEmpty(text) &&
           markers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase));

    private static string? TryReadLatestLog(string gameDir, DateTime startedAt, DateTime observedAt, out bool endsMidLine)
    {
        endsMidLine = false;
        try
        {
            var path = Path.Combine(gameDir, "logs", "latest.log");
            if (!File.Exists(path)) return null;

            // 实际进程开始之前的日志不属于本次；立即重启也不能沿用上一局错误。
            var modified = File.GetLastWriteTime(path);
            if (modified < startedAt || modified > observedAt.AddSeconds(2)) return null;

            var text = GameLogDiagnostics.WithoutChatLines(DiagnosticLogReader.Read(path));
            if (text.Length > 0)
                endsMidLine = text[^1] != '\n' && text[^1] != '\r';
            return text;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadRecentCrashArtifact(GameProcessInfo info)
    {
        try
        {
            var files = new List<string>();
            var directory = Path.Combine(info.GameDir, "crash-reports");
            if (Directory.Exists(directory)) files.AddRange(Directory.EnumerateFiles(directory, "*.txt"));
            // A second game can share its working directory. JVM reports encode the owning PID.
            if (Directory.Exists(info.GameDir) && info.Pid > 0)
                files.AddRange(Directory.EnumerateFiles(info.GameDir, $"hs_err_pid{info.Pid}.log"));
            var observedAt = (info.ExitedAt ?? DateTime.Now).AddSeconds(2);
            foreach (var path in files.Where(f => File.GetLastWriteTime(f) >= info.StartedAt && File.GetLastWriteTime(f) <= observedAt)
                         .OrderByDescending(File.GetLastWriteTime).Take(8))
            {
                var text = GameLogDiagnostics.WithoutChatLines(DiagnosticLogReader.Read(path, includeHead: true));
                // Merely creating a .txt file is not proof of a crash (notes, sync tools, empty files).
                if (text.Contains("---- Minecraft Crash Report ----", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("A fatal error has been detected by the Java Runtime Environment", StringComparison.OrdinalIgnoreCase))
                    return text;
            }
        }
        catch { /* Inaccessible reports do not establish a crash. */ }
        return null;
    }
}
