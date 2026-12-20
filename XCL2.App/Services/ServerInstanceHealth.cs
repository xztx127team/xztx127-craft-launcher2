using System.IO;
using System.Text.RegularExpressions;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal sealed record ServerInstanceHealth(bool IsDamaged, string Message)
{
    internal static ServerInstanceHealth Inspect(ServerInstance instance)
    {
        try
        {
            try
            {
                if ((File.GetAttributes(instance.Directory) & FileAttributes.Directory) == 0)
                    return new(true, "服务器目录不是文件夹");
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            { return new(true, "服务器目录不存在"); }
            if (string.IsNullOrWhiteSpace(instance.LaunchTarget)) return new(true, "未配置服务器启动文件");
            var target = ArchiveImportSafety.Resolve(instance.Directory, instance.LaunchTarget);
            if (!RequiredFileProbe.IsUsable(target, inspectArchive: !instance.LaunchTargetIsScript))
                return new(true, "启动文件缺失、为空或 JAR 已损坏：" + instance.LaunchTarget);

            if (instance.LaunchTargetIsScript && new FileInfo(target).Length <= 128 * 1024)
            {
                // Forge/NeoForge use declared Java argument files. Inspect only these
                // explicit references, without walking worlds/mods or executing scripts.
                var script = File.ReadAllText(target);
                foreach (Match match in Regex.Matches(script, "@(?:\"(?<path>[^\"]+\\.(?:txt|args))\"|(?<path>[^\\s\"<>|]+\\.(?:txt|args)))",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
                {
                    var reference = match.Groups["path"].Value;
                    if (reference.Contains('%') || reference.Contains('$')) continue;
                    // The launcher regenerates this optional file with selected heap limits.
                    if (string.Equals(reference, "user_jvm_args.txt", StringComparison.OrdinalIgnoreCase)) continue;
                    var argsPath = Path.GetFullPath(reference, instance.Directory);
                    if (!RequiredFileProbe.IsUsable(argsPath)) return new(true, "启动参数文件缺失或为空：" + reference);
                    if (new FileInfo(argsPath).Length > 128 * 1024) continue;
                    var arguments = WindowsArgumentCodec.Split(string.Join("\n", File.ReadLines(argsPath)
                        .Where(line => !line.TrimStart().StartsWith('#'))));
                    for (var index = 0; index < arguments.Count; index++)
                    {
                        var argument = arguments[index];
                        string? classPath = null;
                        if (argument is "-p" or "--module-path" or "-cp" or "-classpath" or "--class-path")
                        {
                            if (index + 1 < arguments.Count) classPath = arguments[++index];
                        }
                        else if (argument.StartsWith("-DlegacyClassPath=", StringComparison.Ordinal))
                            classPath = argument["-DlegacyClassPath=".Length..];
                        if (classPath == null) continue;
                        foreach (var library in classPath.Split(';', StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (!library.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || library.IndexOfAny(new[] { '%', '$', '*' }) >= 0) continue;
                            var libraryPath = Path.GetFullPath(library, instance.Directory);
                            if (!RequiredFileProbe.IsUsable(libraryPath, inspectArchive: true))
                                return new(true, "启动所需的依赖 JAR 缺失或损坏：" + library);
                        }
                    }
                }
            }
            return new(false, "");
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or NotSupportedException)
        { return new(true, "启动配置无效：" + error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or RegexMatchTimeoutException)
        { return new(false, "状态待检查：文件暂时无法读取。" + error.Message); }
    }
}
