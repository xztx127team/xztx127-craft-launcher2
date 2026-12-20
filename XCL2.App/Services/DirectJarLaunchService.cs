using System.Diagnostics;
using System.IO;
using System.Text;
using XCL2.App.Models;

namespace XCL2.App.Services;

public sealed record DirectJarRequest(string JavaPath, string JarPath, string WorkingDirectory,
    string? JvmArguments = null, string? JarArguments = null);

/// <summary>User-selected executable JARs do not pass through Minecraft metadata, account or repair services.</summary>
public static class DirectJarLaunchService
{
    private sealed record Plan(string Java, string Jar, string Directory, IReadOnlyList<string> Arguments);

    public static GameProcessInfo Start(DirectJarRequest request) => Start(request, null);

    internal static GameProcessInfo Start(DirectJarRequest request, string? archiveDirectory)
    {
        var plan = Prepare(request);
        var process = new Process { StartInfo = CreateStartInfo(plan), EnableRaisingEvents = true };
        try
        {
            if (!process.Start()) throw new InvalidOperationException("Java 没有创建新进程。");
        }
        catch { process.Dispose(); throw; }
        var session = new GameProcessInfo(process, "直接 JAR · " + Path.GetFileName(plan.Jar), "直接 Java", plan.Directory);
        session.BeginReadOutput();
        // Saving an optional convenience artifact must never change a successfully created process into a launch failure.
        try { SaveScript(plan, archiveDirectory); }
        catch (Exception error)
        {
            try { ErrorPresenter.LogFallback("Java 已启动，但本次 JAR 启动脚本未能归档", error); }
            catch { /* Diagnostics must not hide a process that has already started. */ }
        }
        return session;
    }

    public static string Export(DirectJarRequest request) => Export(request, null);

    internal static string Export(DirectJarRequest request, string? archiveDirectory)
        => SaveScript(Prepare(request), archiveDirectory);

    internal static ProcessStartInfo BuildStartInfo(DirectJarRequest request) => CreateStartInfo(Prepare(request));

    private static ProcessStartInfo CreateStartInfo(Plan plan)
    {
        var start = new ProcessStartInfo
        {
            FileName = plan.Java, WorkingDirectory = plan.Directory, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        // No launcher GPU override is applied to this standalone Java entry point.
        foreach (var argument in plan.Arguments) start.ArgumentList.Add(argument);
        return start;
    }

    private static string SaveScript(Plan plan, string? archiveDirectory)
    {
        var script = LaunchScriptExportPolicy.Runnable(plan.Java, plan.Directory, plan.Arguments, highPerformanceGpu: false);
        return LaunchScriptArchive.Save(Path.GetDirectoryName(plan.Jar)!, "direct-jar-" + Path.GetFileNameWithoutExtension(plan.Jar), script, archiveDirectory);
    }

    private static Plan Prepare(DirectJarRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string FullPath(string value, string label)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) || !Path.IsPathFullyQualified(value))
                throw new InvalidDataException(label + "必须是明确的完整本地路径。");
            return Path.GetFullPath(value);
        }
        var java = FullPath(request.JavaPath, "Java 程序");
        var jar = FullPath(request.JarPath, "JAR 文件");
        var directory = FullPath(request.WorkingDirectory, "工作目录");
        if (!File.Exists(java)) throw new FileNotFoundException("所选 Java 程序不存在，请重新选择 java.exe 或 javaw.exe。", java);
        if (OperatingSystem.IsWindows() && !Path.GetExtension(java).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择可直接执行的 Java .exe 程序，不能使用脚本或快捷方式。");
        if (!Path.GetExtension(jar).Equals(".jar", StringComparison.OrdinalIgnoreCase) || !File.Exists(jar))
            throw new FileNotFoundException("所选 .jar 文件不存在。", jar);
        if (new FileInfo(jar).Length == 0) throw new InvalidDataException("所选 JAR 文件为空，无法执行。");
        if (!System.IO.Directory.Exists(directory)) throw new DirectoryNotFoundException("所选 Java 工作目录不存在：" + directory);
        var jvm = ParseArguments(request.JvmArguments, "JVM 参数");
        // The Java launcher expands argument files before it interprets option/value pairs.
        // A value such as -cp @other.args must not smuggle in a different launch entry point.
        if (jvm.Any(argument => argument.StartsWith('@')))
            throw new InvalidDataException("此入口不展开 JVM 参数文件，请直接填写 JVM 参数，以保留所选 JAR 启动入口。");
        var pairedOptions = new HashSet<string>(StringComparer.Ordinal)
        {
            "-cp", "-classpath", "--class-path", "-p", "--module-path", "--upgrade-module-path", "--add-modules",
            "--limit-modules", "--add-exports", "--add-opens", "--add-reads", "--patch-module", "--enable-native-access", "--enable-finalization"
        };
        for (var index = 0; index < jvm.Count; index++)
        {
            var argument = jvm[index];
            if (argument is "-jar" or "-m" or "--module" or "--source" or "-version" or "--version" or "-help" or "--help" or "-h" or "-?" or "--list-modules" or "--describe-module"
                || argument.StartsWith("--module=", StringComparison.Ordinal) || argument.StartsWith("--source=", StringComparison.Ordinal)
                || argument.StartsWith('@') || !argument.StartsWith('-'))
                throw new InvalidDataException("JVM 参数不能替换已选择的 JAR 启动入口；请将程序自身的参数填入“JAR 程序参数”。");
            if (pairedOptions.Contains(argument))
            {
                if (++index >= jvm.Count || jvm[index].Length == 0 || jvm[index].StartsWith('-'))
                    throw new InvalidDataException("JVM 参数缺少值：" + argument);
            }
        }
        MemoryLaunchPreviewPolicy.ValidateJavaHeap(jvm, JavaService.TryGetJavaBitness(java));
        jvm.Add("-jar"); jvm.Add(jar); jvm.AddRange(ParseArguments(request.JarArguments, "JAR 程序参数"));
        return new(java, jar, directory, jvm);
    }

    private static List<string> ParseArguments(string? text, string label)
    {
        if (string.IsNullOrWhiteSpace(text)) return new();
        if (text.Length > 1024 * 1024 || text.Contains('\0')) throw new InvalidDataException(label + "过长或包含空字符。");
        List<string> parsed;
        try { parsed = LauncherService.SplitArgsRespectingQuotes(text); }
        catch (FormatException error) { throw new InvalidDataException(label + "中有未闭合的双引号。", error); }
        if (parsed.Count > 32768 || parsed.Any(argument => argument.Any(char.IsControl)))
            throw new InvalidDataException(label + "包含无法安全传给 Java 的控制字符。");
        return parsed;
    }
}
