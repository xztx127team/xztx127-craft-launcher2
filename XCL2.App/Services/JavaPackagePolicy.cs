namespace XCL2.App.Services;

public enum JavaPackageKind { Jdk, Jre }

internal static class JavaPackagePolicy
{
    internal static bool IsRuntimeCandidate(string javawPath, JavaPackageKind kind, Func<string, bool> exists)
    {
        var bin = System.IO.Path.GetDirectoryName(javawPath);
        return bin != null && string.Equals(System.IO.Path.GetFileName(bin), "bin", StringComparison.OrdinalIgnoreCase)
            && exists(System.IO.Path.Combine(bin, "java.exe"))
            && (kind != JavaPackageKind.Jdk || exists(System.IO.Path.Combine(bin, "javac.exe")));
    }

    internal static string ImageType(JavaPackageKind kind) => kind switch
    {
        JavaPackageKind.Jdk => "jdk",
        JavaPackageKind.Jre => "jre",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static string AdoptiumAssetsUrl(int major, string arch, JavaPackageKind kind)
    {
        if (major is < 8 or > 999) throw new ArgumentOutOfRangeException(nameof(major));
        if (arch is not ("x64" or "x86")) throw new ArgumentOutOfRangeException(nameof(arch));
        return $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?os=windows&image_type={ImageType(kind)}&architecture={arch}&vendor=eclipse";
    }

    internal static bool ShouldPrompt(bool suppressed, bool verifiedRuntimeFound) => !suppressed && !verifiedRuntimeFound;
    internal const string JreWarning = "有些模组或安装工具依赖 JDK，建议下载 JDK。JRE 只包含运行环境；是否忽略建议并继续下载 JRE？";
}
