using System.IO;

namespace XCL2.App.Services;

internal static class GraphicsNativeLibraryPolicy
{
    internal static IReadOnlyList<string> DependencyDirectories(IEnumerable<string> arguments)
    {
        var prefixes = new[] { "-Dorg.lwjgl.opengl.libname=", "-Dorg.lwjgl.vulkan.libname=" };
        return arguments.Select(argument => prefixes.FirstOrDefault(prefix => argument.StartsWith(prefix, StringComparison.Ordinal)) is { } prefix
                ? argument[prefix.Length..] : null)
            .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
            .Select(path => Path.GetDirectoryName(Path.GetFullPath(path!))!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static void ApplyDependencySearchPath(IDictionary<string, string?> environment, IEnumerable<string> arguments)
    {
        var directories = DependencyDirectories(arguments);
        if (directories.Count == 0) return;
        var key = environment.Keys.FirstOrDefault(name => name.Equals("PATH", StringComparison.OrdinalIgnoreCase)) ?? "PATH";
        environment.TryGetValue(key, out var previous);
        var entries = directories.Concat((previous ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        environment[key] = string.Join(';', entries);
    }

    internal static IReadOnlyList<string> BuildArguments(string? openGlPath, string? vulkanPath, string javaPath, bool hasLwjgl3, bool validateFiles = true)
    {
        var result = new List<string>();
        foreach (var item in new[] { (openGlPath, "org.lwjgl.opengl.libname"), (vulkanPath, "org.lwjgl.vulkan.libname") })
        {
            if (string.IsNullOrWhiteSpace(item.Item1)) continue;
            if (!hasLwjgl3) throw new InvalidOperationException("自定义图形库仅支持 LWJGL 3；该旧版本请保留系统驱动。不会修改 Java 或系统 DLL。");
            if (!Path.IsPathFullyQualified(item.Item1.Trim())) throw new InvalidOperationException("图形 DLL 必须使用完整路径。");
            var path = Path.GetFullPath(item.Item1.Trim());
            if (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("图形库路径必须是 DLL 文件：" + path);
            if (!validateFiles)
            {
                result.Add("-D" + item.Item2 + "=" + path);
                continue;
            }
            if (!File.Exists(path))
                throw new InvalidOperationException("找不到实例设置的图形 DLL：" + path);
            var javaArch = JavaExecutableArchitecture.TryReadArchitecture(javaPath);
            var libraryArch = JavaExecutableArchitecture.TryReadArchitecture(path);
            if (javaArch == null || libraryArch == null || javaArch != libraryArch)
                throw new InvalidOperationException("图形 DLL 与 Java 架构不匹配或不是有效 PE 文件：" + path);
            result.Add("-D" + item.Item2 + "=" + path);
        }
        return result;
    }
}
