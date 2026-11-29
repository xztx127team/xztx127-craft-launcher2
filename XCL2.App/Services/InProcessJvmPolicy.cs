using System.IO;
using System.Runtime.InteropServices;

namespace XCL2.App.Services;

internal static class InProcessJvmPolicy
{
    internal sealed record ArgumentPlan(string MainClass, IReadOnlyList<string> VmOptions, IReadOnlyList<string> GameArguments);
    internal const string Warning = "内嵌 JVM 会把 Java 虚拟机直接加载到启动器进程中，不会创建独立的游戏 Java 进程。关闭或重启启动器会结束游戏，未保存的数据可能丢失。游戏、模组、原生库崩溃或 System.exit 也可能直接结束整个启动器，无法保证弹出退出提示。每次启动器运行期间只能创建一次 JVM，结束后需重启启动器才能再次使用。建议先备份世界。";

    internal static ArgumentPlan Parse(IReadOnlyList<string> arguments, string gameDirectory)
    {
        if (arguments.Count > 32768 || arguments.Any(arg => arg == null || arg.Contains('\0') || arg.Length > 128 * 1024))
            throw new InvalidDataException("内嵌 JVM 参数数量、长度或内容无效。");
        var cp = arguments.ToList().FindIndex(value => value is "-cp" or "-classpath");
        if (cp < 0 || cp + 2 >= arguments.Count || string.IsNullOrWhiteSpace(arguments[cp + 1]))
            throw new InvalidDataException("内嵌 JVM 需要明确的 classpath 与主类；不支持可执行 JAR 或模块主入口。");
        var main = arguments[cp + 2];
        if (string.IsNullOrWhiteSpace(main) || main.StartsWith('-') || main.Contains('/') || main.Contains('\\') || main.Any(char.IsWhiteSpace))
            throw new InvalidDataException("Java 主类名称无效。");
        var options = new List<string>();
        var paired = new HashSet<string>(StringComparer.Ordinal)
        { "--add-reads", "--add-exports", "--add-opens", "--add-modules", "--limit-modules", "--module-path", "--patch-module", "--upgrade-module-path", "--enable-native-access" };
        for (var i = 0; i < cp; i++)
        {
            var argument = arguments[i];
            if (argument.StartsWith('@') || argument is "-jar" or "-m" or "--module" or "-version" or "--version" or "-help" or "--help" ||
                argument.StartsWith("-agentlib:", StringComparison.OrdinalIgnoreCase) || argument.StartsWith("-agentpath:", StringComparison.OrdinalIgnoreCase) ||
                argument.StartsWith("-javaagent:", StringComparison.OrdinalIgnoreCase) || argument.StartsWith("-Xrun", StringComparison.OrdinalIgnoreCase) ||
                argument.StartsWith("-XX:OnError=", StringComparison.OrdinalIgnoreCase) || argument.StartsWith("-XX:OnOutOfMemoryError=", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("内嵌 JVM 暂不支持代理、调试注入、错误处理命令、参数文件或命令行专属入口，请使用独立进程模式。参数类型：" + argument.Split(new[] { '=', ':' })[0]);
            if (paired.Contains(argument))
            {
                if (++i >= cp || string.IsNullOrWhiteSpace(arguments[i]) || arguments[i].StartsWith('-'))
                    throw new InvalidDataException("JVM 模块参数缺少值：" + argument);
                options.Add(argument + "=" + arguments[i]);
            }
            else if (argument.StartsWith("-D", StringComparison.Ordinal) || argument.StartsWith("-X", StringComparison.Ordinal) ||
                argument.StartsWith("-verbose", StringComparison.Ordinal) || paired.Any(key => argument.StartsWith(key + "=", StringComparison.Ordinal)))
                options.Add(argument);
            else throw new InvalidDataException("此 JVM 选项尚未支持内嵌调用，请改用独立进程模式：" + argument.Split(new[] { '=', ':' })[0]);
        }
        options.RemoveAll(option => option.StartsWith("-Djava.class.path=", StringComparison.Ordinal) || option.StartsWith("-Duser.dir=", StringComparison.Ordinal));
        options.Add("-Djava.class.path=" + arguments[cp + 1]);
        options.Add("-Duser.dir=" + Path.GetFullPath(gameDirectory));
        if (!options.Contains("-Xrs")) options.Add("-Xrs");
        return new(main, options, arguments.Skip(cp + 3).ToArray());
    }

    internal static string FindJvmLibrary(string javaExecutable)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("内嵌 JVM 后端当前仅支持 Windows。");
        var java = Path.GetFullPath(javaExecutable);
        if (!File.Exists(java)) throw new FileNotFoundException("找不到所选 Java 可执行文件。", java);
        ArchiveImportSafety.CheckLinks(java);
        var bin = Path.GetDirectoryName(java)!;
        var candidates = new[] { Path.Combine(bin, "server", "jvm.dll"), Path.Combine(bin, "client", "jvm.dll"), Path.Combine(bin, "..", "jre", "bin", "server", "jvm.dll"), Path.Combine(bin, "..", "jre", "bin", "client", "jvm.dll") };
        var host = RuntimeInformation.ProcessArchitecture switch { Architecture.X64 => "amd64", Architecture.X86 => "x86", Architecture.Arm64 => "aarch64", _ => "unsupported" };
        foreach (var candidate in candidates.Select(Path.GetFullPath))
        {
            ArchiveImportSafety.CheckLinks(candidate);
            if (!File.Exists(candidate)) continue;
            if (JavaExecutableArchitecture.TryReadArchitecture(candidate) != host)
                throw new InvalidOperationException("内嵌 JVM 的 jvm.dll 架构必须与启动器进程完全一致；请选择匹配的 Java 或改用独立进程模式。");
            return candidate;
        }
        throw new FileNotFoundException("所选 Java 中找不到可加载的 server/client jvm.dll，请安装完整 JDK/JRE 或使用独立进程模式。");
    }
}
