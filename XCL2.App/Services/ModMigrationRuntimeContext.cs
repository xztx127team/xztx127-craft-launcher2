using System.IO;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

public sealed record ModMigrationRuntimeVersions(string? JavaVersion, string? FmlVersion, IReadOnlyList<string> Warnings)
{ public string? RawJavaVersion { get; init; } }

/// <summary>Use the executable/output of the successfully validated owned game session, never a guessed configured Java.</summary>
public static class ModMigrationRuntimeContext
{
    public static async Task<ModMigrationRuntimeVersions> ResolveAsync(string? validatedJavaExecutable,
        string? validatedSessionOutput, string loader, string loaderVersion, CancellationToken ct = default)
    {
        var warnings = new List<string>(); string? java = null;
        if (!string.IsNullOrWhiteSpace(validatedJavaExecutable))
        {
            try
            {
                ArchiveImportSafety.CheckLinks(validatedJavaExecutable);
                if (File.Exists(validatedJavaExecutable))
                    java = JavaVersionOutputPolicy.ParseVersion(await JavaProcessProbe.ReadVersionOutputAsync(
                        ProbeExecutable(validatedJavaExecutable), TimeSpan.FromSeconds(5), ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { warnings.Add("已验证游戏使用的 Java 无法再次读取版本；涉及 Java 范围的模组将人工核对。"); }
        }
        var fml = ReadLanguageVersion(validatedSessionOutput);
        if (fml == null && ModMigrationCompatibility.NormalizeLoader(loader) == "forge") fml = ForgeLanguageVersion(loaderVersion);
        if (java == null) warnings.Add("没有取得实际 Java 完整版本，未使用主版本代替补丁版本。");
        if (fml == null && ModMigrationCompatibility.NormalizeLoader(loader) is "forge" or "neoforge")
            warnings.Add("没有取得实际语言加载器版本；不会把 NeoForge 构建号或 FancyModLoader 库号直接当作 javafml 语言版本。");
        return new(NormalizeJavaVersion(java), fml, warnings.Distinct().ToArray()) { RawJavaVersion = java };
    }

    private static string ProbeExecutable(string actual)
    {
        if (!Path.GetFileName(actual).Equals("javaw.exe", StringComparison.OrdinalIgnoreCase)) return actual;
        var console = Path.Combine(Path.GetDirectoryName(actual)!, "java.exe");
        ArchiveImportSafety.CheckLinks(console);
        if (!File.Exists(console)) return actual;
        // The paired console launcher avoids javaw's absent console output. Require
        // matching Windows file versions; an unrelated configured JDK is never used.
        var windowed = FileVersionInfo.GetVersionInfo(actual); var paired = FileVersionInfo.GetVersionInfo(console);
        return windowed.FileMajorPart > 0 && windowed.FileMajorPart == paired.FileMajorPart
            && windowed.FileMinorPart == paired.FileMinorPart && windowed.FileBuildPart == paired.FileBuildPart
            && windowed.FilePrivatePart == paired.FilePrivatePart ? console : actual;
    }
    internal static string? NormalizeJavaVersion(string? version)
    {
        if (version == null) return null;
        var legacy = Regex.Match(version, @"^1\.(?<major>[5-8])\.0_(?<update>\d+)(?:-b(?<build>\d+))?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!legacy.Success) return version;
        var normalized = legacy.Groups["major"].Value + ".0." + legacy.Groups["update"].Value;
        return legacy.Groups["build"].Success ? normalized + "+" + legacy.Groups["build"].Value : normalized;
    }

    internal static string? ReadLanguageVersion(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var values = new HashSet<string>(StringComparer.Ordinal);
        // Logs belong to the just-validated clean session. Require the loader's logger;
        // arbitrary chat/name text cannot supply a runtime version.
        foreach (var line in output.Split('\n').Take(20000))
        {
            if (line.Length > 8192 || line.Contains("[CHAT]", StringComparison.OrdinalIgnoreCase)) continue;
            var match = Regex.Match(line, @"\[(?:[A-Za-z0-9_.]+\.)?LanguageProviderLoader/CORE\]:\s*Found language provider javafml, version (?<v>[0-9][0-9A-Za-z.+_-]*)\s*$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            if (match.Success) values.Add(match.Groups["v"].Value);
        }
        return values.Count == 1 ? values.Single() : null;
    }
    internal static string? ForgeLanguageVersion(string loaderVersion)
    {
        // Forge documents javafml/lowcodefml language versions as the Forge major:
        // https://docs.minecraftforge.net/en/1.21.x/gettingstarted/modfiles/
        // This documented relationship is NOT applied to NeoForge/FancyModLoader.
        var match = Regex.Match(loaderVersion, @"^(?<major>\d+)\.\d+(?:\.\d+){0,2}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        return match.Success ? match.Groups["major"].Value : null;
    }
}
