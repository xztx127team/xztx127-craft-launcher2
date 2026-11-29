using System.IO;
using System.Security.Cryptography;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Apply Mojang's per-version Log4j configuration, including cached pre-patch profiles.</summary>
internal static class LauncherLoggingPolicy
{
    internal const string ArgumentTemplate = "-Dlog4j.configurationFile=${path}";
    private const string CorePrefix = "org.apache.logging.log4j:log4j-core:";

    /// <summary>Local launch accepts imported metadata without authorizing arbitrary remote downloads.</summary>
    internal static LoggingClientConfiguration? ResolveForLaunch(VersionDetail detail, out string? warning)
    {
        warning = null;
        try { return Resolve(detail); }
        catch (InvalidDataException ex)
        {
            warning = "日志配置元数据未验证：" + ex.Message;
            // A third-party logging section must not hide the known mitigation for
            // a declared old Log4j core. Resolve without that section before falling back.
            try { return Resolve(new VersionDetail { Libraries = detail.Libraries }); }
            catch (InvalidDataException) { return null; }
        }
    }

    internal static LoggingClientConfiguration? Resolve(VersionDetail detail)
    {
        var declared = detail.Logging?.Client;
        if (declared != null) Validate(declared);
        // Mojang's current client manifests retain old Log4j libraries, but ship
        // different mitigations: a RegexFilter for beta9 and %msg{nolookups} for 2.8+.
        // Never rely solely on formatMsgNoLookups; beta9 does not implement it.
        var cores = (detail.Libraries ?? new()).Select(library => library.Name ?? "")
            .Where(name => name.StartsWith(CorePrefix, StringComparison.Ordinal))
            .Select(name => name[CorePrefix.Length..].Split(':')[0]);
        Version? oldest = null;
        foreach (var core in cores)
        {
            var numeric = core.Split('-', 2)[0];
            if (!Version.TryParse(numeric, out var version))
                throw new InvalidDataException("无法确认 Log4j 版本安全性，请更新实例的依赖元数据。");
            if (version.Major == 2 && version < new Version(2, 17, 1) && (oldest == null || version < oldest))
                oldest = version;
        }
        if (oldest != null) return Official(oldest < new Version(2, 7) ? "client-1.7.xml" : "client-1.12.xml");
        if (declared?.File?.Id is "client-1.7.xml" or "client-1.12.xml")
            return Official(declared.File.Id);
        return declared;
    }

    private static LoggingClientConfiguration Official(string id)
    {
        var legacy = id == "client-1.7.xml";
        var sha1 = legacy ? "50c9cc4af6d853d9fc137c84bcd153e2bd3a9a82" : "bd65e7d2e3c237be76cfbef4c2405033d7f91521";
        return new LoggingClientConfiguration
        {
            Argument = ArgumentTemplate, Type = "log4j2-xml",
            File = new LoggingFile
            {
                Id = id, Sha1 = sha1, Size = legacy ? 966 : 888,
                Url = "https://" + (legacy ? "launcher.mojang.com" : "piston-data.mojang.com") + "/v1/objects/" + sha1 + "/" + id
            }
        };
    }

    internal static void Validate(LoggingClientConfiguration config)
    {
        var file = config.File;
        if (config.Type != "log4j2-xml" || config.Argument != ArgumentTemplate || file == null ||
            string.IsNullOrWhiteSpace(file.Id) || !file.Id.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
            file.Sha1 == null || file.Sha1.Length != 40 || !file.Sha1.All(Uri.IsHexDigit) || file.Size is <= 0 or > 4 * 1024 * 1024 ||
            !Uri.TryCreate(file.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || !uri.IsDefaultPort ||
            uri.Host is not ("launcher.mojang.com" or "launchermeta.mojang.com" or "piston-data.mojang.com" or "piston-meta.mojang.com"))
            throw new InvalidDataException("日志安全配置清单无效，已停止启动或下载。");
    }

    internal static string PathFor(string minecraftDir, LoggingClientConfiguration config)
    {
        Validate(config);
        // Hash-specific paths avoid one profile replacing another profile's verified configuration.
        return ResourceDownloadPath.ResolveChild(Path.Combine(minecraftDir, "assets", "log_configs", config.File!.Sha1.ToLowerInvariant()), config.File.Id);
    }

    internal static bool IsVerified(string path, LoggingClientConfiguration config)
    {
        ArchiveImportSafety.CheckLinks(path);
        if (!File.Exists(path)) return false;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return input.Length == config.File!.Size &&
            Convert.ToHexString(SHA1.HashData(input)).Equals(config.File.Sha1, StringComparison.OrdinalIgnoreCase);
    }

    // Exact official fixtures already pinned by the security regressions. No remote XML is trusted here.
    private static byte[]? BundledBytes(LoggingClientConfiguration config)
    {
        Validate(config);
        var encoded = config.File!.Sha1.ToLowerInvariant() switch
        {
            "bd65e7d2e3c237be76cfbef4c2405033d7f91521" => "PD94bWwgdmVyc2lvbj0iMS4wIiBlbmNvZGluZz0iVVRGLTgiPz4KPENvbmZpZ3VyYXRpb24gc3RhdHVzPSJXQVJOIj4KICAgIDxBcHBlbmRlcnM+CiAgICAgICAgPENvbnNvbGUgbmFtZT0iU3lzT3V0IiB0YXJnZXQ9IlNZU1RFTV9PVVQiPgogICAgICAgICAgICA8TGVnYWN5WE1MTGF5b3V0IC8+CiAgICAgICAgPC9Db25zb2xlPgogICAgICAgIDxSb2xsaW5nUmFuZG9tQWNjZXNzRmlsZSBuYW1lPSJGaWxlIiBmaWxlTmFtZT0ibG9ncy9sYXRlc3QubG9nIiBmaWxlUGF0dGVybj0ibG9ncy8lZHt5eXl5LU1NLWRkfS0laS5sb2cuZ3oiPgogICAgICAgICAgICA8UGF0dGVybkxheW91dCBwYXR0ZXJuPSJbJWR7SEg6bW06c3N9XSBbJXQvJWxldmVsXTogJW1zZ3tub2xvb2t1cHN9JW4iIC8+CiAgICAgICAgICAgIDxQb2xpY2llcz4KICAgICAgICAgICAgICAgIDxUaW1lQmFzZWRUcmlnZ2VyaW5nUG9saWN5IC8+CiAgICAgICAgICAgICAgICA8T25TdGFydHVwVHJpZ2dlcmluZ1BvbGljeSAvPgogICAgICAgICAgICA8L1BvbGljaWVzPgogICAgICAgIDwvUm9sbGluZ1JhbmRvbUFjY2Vzc0ZpbGU+CiAgICA8L0FwcGVuZGVycz4KICAgIDxMb2dnZXJzPgogICAgICAgIDxSb290IGxldmVsPSJpbmZvIj4KICAgICAgICAgICAgPGZpbHRlcnM+CiAgICAgICAgICAgICAgICA8TWFya2VyRmlsdGVyIG1hcmtlcj0iTkVUV09SS19QQUNLRVRTIiBvbk1hdGNoPSJERU5ZIiBvbk1pc21hdGNoPSJORVVUUkFMIiAvPgogICAgICAgICAgICA8L2ZpbHRlcnM+CiAgICAgICAgICAgIDxBcHBlbmRlclJlZiByZWY9IlN5c091dCIvPgogICAgICAgICAgICA8QXBwZW5kZXJSZWYgcmVmPSJGaWxlIi8+CiAgICAgICAgPC9Sb290PgogICAgPC9Mb2dnZXJzPgo8L0NvbmZpZ3VyYXRpb24+",
            "39384bd14c0606d812afec88d8aff595b2587dd9" => "PD94bWwgdmVyc2lvbj0iMS4wIiBlbmNvZGluZz0iVVRGLTgiPz4NCjxDb25maWd1cmF0aW9uIHN0YXR1cz0iV0FSTiI+DQogICAgPEFwcGVuZGVycz4NCiAgICAgICAgPENvbnNvbGUgbmFtZT0iU3lzT3V0IiB0YXJnZXQ9IlNZU1RFTV9PVVQiPg0KICAgICAgICAgICAgPExlZ2FjeVhNTExheW91dCAvPg0KICAgICAgICA8L0NvbnNvbGU+DQogICAgICAgIDxSb2xsaW5nUmFuZG9tQWNjZXNzRmlsZSBuYW1lPSJGaWxlIiBmaWxlTmFtZT0ibG9ncy9sYXRlc3QubG9nIiBmaWxlUGF0dGVybj0ibG9ncy8lZHt5eXl5LU1NLWRkfS0laS5sb2cuZ3oiPg0KICAgICAgICAgICAgPFBhdHRlcm5MYXlvdXQgcGF0dGVybj0iWyVke0hIOm1tOnNzfV0gWyV0LyVsZXZlbF06ICVtc2d7bm9sb29rdXBzfSVuIiAvPg0KICAgICAgICAgICAgPFBvbGljaWVzPg0KICAgICAgICAgICAgICAgIDxUaW1lQmFzZWRUcmlnZ2VyaW5nUG9saWN5IC8+DQogICAgICAgICAgICAgICAgPE9uU3RhcnR1cFRyaWdnZXJpbmdQb2xpY3kgLz4NCiAgICAgICAgICAgIDwvUG9saWNpZXM+DQogICAgICAgIDwvUm9sbGluZ1JhbmRvbUFjY2Vzc0ZpbGU+DQogICAgICAgIDxMaXN0ZW5lciBuYW1lPSJUcmFjeSI+DQogICAgICAgICAgICA8UGF0dGVybkxheW91dCBwYXR0ZXJuPSIoJUY6JUwpOiAlbXNne25vbG9va3Vwc30lbiIgLz4NCiAgICAgICAgPC9MaXN0ZW5lcj4NCiAgICA8L0FwcGVuZGVycz4NCiAgICA8TG9nZ2Vycz4NCiAgICAgICAgPFJvb3QgbGV2ZWw9ImluZm8iPg0KICAgICAgICAgICAgPGZpbHRlcnM+DQogICAgICAgICAgICAgICAgPE1hcmtlckZpbHRlciBtYXJrZXI9Ik5FVFdPUktfUEFDS0VUUyIgb25NYXRjaD0iREVOWSIgb25NaXNtYXRjaD0iTkVVVFJBTCIgLz4NCiAgICAgICAgICAgIDwvZmlsdGVycz4NCiAgICAgICAgICAgIDxBcHBlbmRlclJlZiByZWY9IlN5c091dCIvPg0KICAgICAgICAgICAgPEFwcGVuZGVyUmVmIHJlZj0iRmlsZSIvPg0KICAgICAgICAgICAgPEFwcGVuZGVyUmVmIHJlZj0iVHJhY3kiLz4NCiAgICAgICAgPC9Sb290Pg0KICAgIDwvTG9nZ2Vycz4NCjwvQ29uZmlndXJhdGlvbj4=",
            "50c9cc4af6d853d9fc137c84bcd153e2bd3a9a82" => "PD94bWwgdmVyc2lvbj0iMS4wIiBlbmNvZGluZz0iVVRGLTgiPz4KPENvbmZpZ3VyYXRpb24gc3RhdHVzPSJXQVJOIj4KICAgIDxBcHBlbmRlcnM+CiAgICAgICAgPENvbnNvbGUgbmFtZT0iU3lzT3V0IiB0YXJnZXQ9IlNZU1RFTV9PVVQiPgogICAgICAgICAgICA8WE1MTGF5b3V0IC8+CiAgICAgICAgPC9Db25zb2xlPgogICAgICAgIDxSb2xsaW5nUmFuZG9tQWNjZXNzRmlsZSBuYW1lPSJGaWxlIiBmaWxlTmFtZT0ibG9ncy9sYXRlc3QubG9nIiBmaWxlUGF0dGVybj0ibG9ncy8lZHt5eXl5LU1NLWRkfS0laS5sb2cuZ3oiPgogICAgICAgICAgICA8UGF0dGVybkxheW91dCBwYXR0ZXJuPSJbJWR7SEg6bW06c3N9XSBbJXQvJWxldmVsXTogJW1zZyVuIiAvPgogICAgICAgICAgICA8UG9saWNpZXM+CiAgICAgICAgICAgICAgICA8VGltZUJhc2VkVHJpZ2dlcmluZ1BvbGljeSAvPgogICAgICAgICAgICAgICAgPE9uU3RhcnR1cFRyaWdnZXJpbmdQb2xpY3kgLz4KICAgICAgICAgICAgPC9Qb2xpY2llcz4KICAgICAgICA8L1JvbGxpbmdSYW5kb21BY2Nlc3NGaWxlPgogICAgPC9BcHBlbmRlcnM+CiAgICA8TG9nZ2Vycz4KICAgICAgICA8Um9vdCBsZXZlbD0iaW5mbyI+CiAgICAgICAgICAgIDxmaWx0ZXJzPgogICAgICAgICAgICAgICAgPE1hcmtlckZpbHRlciBtYXJrZXI9Ik5FVFdPUktfUEFDS0VUUyIgb25NYXRjaD0iREVOWSIgb25NaXNtYXRjaD0iTkVVVFJBTCIgLz4KICAgICAgICAgICAgICAgIDxSZWdleEZpbHRlciByZWdleD0iKD9zKS4qXCRce1tefV0qXH0uKiIgb25NYXRjaD0iREVOWSIgb25NaXNtYXRjaD0iTkVVVFJBTCIvPgogICAgICAgICAgICA8L2ZpbHRlcnM+CiAgICAgICAgICAgIDxBcHBlbmRlclJlZiByZWY9IlN5c091dCIvPgogICAgICAgICAgICA8QXBwZW5kZXJSZWYgcmVmPSJGaWxlIi8+CiAgICAgICAgPC9Sb290PgogICAgPC9Mb2dnZXJzPgo8L0NvbmZpZ3VyYXRpb24+",
            _ => null
        };
        if (encoded == null) return null;
        var bytes = Convert.FromBase64String(encoded);
        return bytes.LongLength == config.File.Size && Convert.ToHexString(SHA1.HashData(bytes)).Equals(config.File.Sha1, StringComparison.OrdinalIgnoreCase)
            ? bytes : null;
    }

    internal static bool HasBundledConfiguration(LoggingClientConfiguration config) => BundledBytes(config) != null;

    // Only a manifest that explicitly declares exclusively patched Log4j 2 cores may omit an
    // unavailable optional logging layout. Unknown/shaded cores do not prove the mitigation optional.
    internal static bool CanUseDefaultLogging(VersionDetail detail)
    {
        var cores = detail.Libraries.Select(library => library.Name ?? "")
            .Where(name => name.StartsWith(CorePrefix, StringComparison.Ordinal))
            .Select(name => name[CorePrefix.Length..].Split(':')[0]).ToArray();
        return cores.Length > 0 && cores.All(core => Version.TryParse(core, out var version)
            && version.Major == 2 && version >= new Version(2, 17, 1));
    }

    internal static string MaterializeBundledConfiguration(string minecraftDir, LoggingClientConfiguration config)
    {
        var bytes = BundledBytes(config) ?? throw new InvalidDataException("没有与本实例匹配的内置日志安全配置。");
        var path = PathFor(minecraftDir, config);
        ArchiveImportSafety.CheckLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            ArchiveImportSafety.CheckLinks(path);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        if (!IsVerified(path, config)) throw new InvalidDataException("内置日志安全配置写入校验失败。");
        return path;
    }

    internal static void ApplyArguments(List<string> jvmArguments, string path)
    {
        jvmArguments.RemoveAll(IsProtectedArgument);
        jvmArguments.Add("-Dlog4j.configurationFile=" + Path.GetFullPath(path));
        jvmArguments.Add("-Dlog4j2.formatMsgNoLookups=true");
    }

    internal static bool IsProtectedArgument(string argument) =>
        new[] { "-Dlog4j.configurationFile", "-Dlog4j2.configurationFile", "-Dlog4j2.formatMsgNoLookups" }
            .Any(key => argument.Equals(key, StringComparison.OrdinalIgnoreCase) ||
                argument.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
}
