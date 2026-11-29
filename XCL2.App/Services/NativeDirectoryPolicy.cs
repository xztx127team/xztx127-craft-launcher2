using System.IO;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal static class NativeDirectoryPolicy
{
    internal sealed record DirectoryInspection(bool HasCompatibleDll, bool HasDllFiles,
        bool HasUnverifiedFiles, IReadOnlyList<string> Warnings);

    internal static string Resolve(string clientDirectory, string? architecture = null)
    {
        var nativeRoot = Path.Combine(clientDirectory, "natives");
        var current = MinecraftPlatformRulePolicy.CurrentArchitecture;
        if (architecture == null || architecture == current) return nativeRoot;
        if (architecture is not ("x86" or "amd64" or "aarch64" or "arm" or "ia64"))
            throw new InvalidDataException("未知的 Java 本机库架构。");
        return Path.Combine(nativeRoot, "java-" + architecture);
    }

    internal static bool HasCompatibleDll(string directory, string? architecture = null)
        => Inspect(directory, architecture).HasCompatibleDll;

    internal static DirectoryInspection Inspect(string directory, string? architecture = null)
    {
        ArchiveImportSafety.CheckLinks(directory);
        var warnings = new List<string>();
        FileAttributes attributes;
        try { attributes = File.GetAttributes(directory); }
        catch (FileNotFoundException) { return new(false, false, false, warnings); }
        catch (DirectoryNotFoundException) { return new(false, false, false, warnings); }
        if ((attributes & FileAttributes.Directory) == 0) return new(false, false, false, warnings);
        var arch = architecture ?? MinecraftPlatformRulePolicy.CurrentArchitecture;
        var compatible = false; var files = false; var unverified = false;
        foreach (var file in Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly))
        {
            files = true;
            try
            {
                ArchiveImportSafety.CheckLinks(file);
                var actual = JavaExecutableArchitecture.TryReadArchitecture(file);
                if (actual == arch) compatible = true;
                else if (actual == null) { unverified = true; warnings.Add("现有 DLL 架构未能识别：" + file); }
            }
            catch (InvalidDataException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { unverified = true; warnings.Add("现有 DLL 未能读取：" + file + "（" + ex.Message + "）"); }
        }
        return new(compatible, files, unverified, warnings);
    }
}
