using System.Collections.Immutable;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services.Plugins;

/// <summary>A review is a proposal, never an authorization. Only Retained was authorized previously.</summary>
internal sealed record PluginPermissionReview(ImmutableArray<string> Required, ImmutableArray<string> Retained,
    ImmutableArray<string> Added, ImmutableArray<string> Removed, ImmutableArray<string> Pending,
    ImmutableArray<string> Undeclared)
{
    internal ImmutableArray<string> Reapproval { get; init; } = ImmutableArray<string>.Empty;
}

internal static class PluginAuthorizationPolicy
{
    internal static PluginPermissionReview Review(IEnumerable<string> declared, IEnumerable<string> inferred,
        IEnumerable<string> previousDeclared, IEnumerable<string> previousGranted, bool requireSensitiveReview = false)
    {
        static HashSet<string> Current(IEnumerable<string> values)
        {
            var result = values.ToHashSet(StringComparer.Ordinal);
            if (result.Any(value => !PluginPermissionNames.All.Contains(value, StringComparer.Ordinal)))
                throw new InvalidDataException("插件申请了未知权限，不能自动授权。");
            return result;
        }
        static ImmutableArray<string> Sorted(IEnumerable<string> values) => values.Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal).ToImmutableArray();
        var authored = Current(declared); var detected = Current(inferred);
        var requestedPermissions = authored.Union(detected, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        // Historical settings can contain removed capabilities. They are discarded, never revived.
        var old = previousDeclared.Where(value => PluginPermissionNames.All.Contains(value, StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var retained = previousGranted.Where(value => old.Contains(value) && requestedPermissions.Contains(value)).ToHashSet(StringComparer.Ordinal);
        var reapproval = requireSensitiveReview ? retained.Where(PluginPermissionCatalog.RequiresUpgradeReview).ToArray() : Array.Empty<string>();
        retained.ExceptWith(reapproval);
        return new(Sorted(requestedPermissions), Sorted(retained), Sorted(requestedPermissions.Except(old)), Sorted(old.Except(requestedPermissions)),
            Sorted(requestedPermissions.Except(retained)), Sorted(detected.Except(authored))) { Reapproval = Sorted(reapproval) };
    }

    /// <summary>Content identity, not a publisher certificate. Never load plugin code while hashing.</summary>
    internal static string ComputePayloadFingerprint(string entryPath, bool isolatedPackage = true)
    {
        entryPath = Path.GetFullPath(entryPath);
        var root = Path.GetDirectoryName(entryPath) ?? throw new InvalidDataException("插件入口没有父目录。");
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        long total = 0; var directories = 0;
        void Add(string path)
        {
            RequirePhysicalPath(path);
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative == ".xcl-plugin.json") return; // local install-instance suffix is not plugin code
            if (relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                throw new InvalidDataException("插件校验文件位于安装目录之外。");
            if (files.ContainsKey(relative)) return;
            if (files.Count >= 10000) throw new InvalidDataException("插件校验文件数量超过上限。");
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            total = checked(total + input.Length);
            if (total > 512L * 1024 * 1024) throw new InvalidDataException("插件内容超过授权校验大小上限。");
            files.Add(relative, Convert.ToHexString(SHA256.HashData(input)));
        }
        if (isolatedPackage)
        {
            void Walk(string directory, int depth = 0)
            {
                if (depth > 64 || ++directories > 10000) throw new InvalidDataException("插件目录嵌套或数量超过授权校验上限。");
                RequirePhysicalPath(directory);
                foreach (var file in Directory.EnumerateFiles(directory)) Add(file);
                foreach (var child in Directory.EnumerateDirectories(directory)) Walk(child, depth + 1);
            }
            Walk(root);
            if (!files.ContainsKey(Path.GetFileName(entryPath))) throw new FileNotFoundException("插件入口不存在。", entryPath);
        }
        else
        {
            foreach (var path in GetLoosePayloadFiles(entryPath)) Add(path);
        }
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(files)));
    }

    /// <summary>Deterministic bounded import set for a loose legacy entry; never copy sibling plugins wholesale.</summary>
    internal static ImmutableArray<string> GetLoosePayloadFiles(string entryPath)
    {
        entryPath = Path.GetFullPath(entryPath);
        var root = Path.GetDirectoryName(entryPath) ?? throw new InvalidDataException("插件入口没有父目录。");
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        void Add(string path)
        {
            path = Path.GetFullPath(path);
            if (!string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("散装插件依赖超出入口目录。");
            RequirePhysicalPath(path);
            if (!files.Add(path)) return;
            total = checked(total + new FileInfo(path).Length);
            if (files.Count > 4096 || total > 512L * 1024 * 1024)
                throw new InvalidDataException("散装插件依赖超过导入校验上限。");
        }
        RequirePhysicalPath(entryPath);
        var pending = new Queue<string>(); pending.Enqueue(entryPath);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var extension in new[] { ".deps.json", ".runtimeconfig.json", ".runtimeconfig.dev.json" })
        {
            var file = Path.ChangeExtension(entryPath, extension);
            if (File.Exists(file)) Add(file);
        }
        if (Path.GetExtension(entryPath).Equals(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.ChangeExtension(entryPath, ".dll")))
            pending.Enqueue(Path.ChangeExtension(entryPath, ".dll"));
        while (pending.TryDequeue(out var path))
        {
            if (!visited.Add(path)) continue;
            Add(path);
            using var input = File.OpenRead(path); using var pe = new PEReader(input);
            if (!pe.HasMetadata) continue;
            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.AssemblyReferences)
            {
                var name = reader.GetString(reader.GetAssemblyReference(handle).Name);
                if (name != Path.GetFileName(name) || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name is "." or "..")
                    throw new InvalidDataException("插件依赖程序集名称无效。");
                var dependency = Path.Combine(root, name + ".dll");
                if (File.Exists(dependency) && name != typeof(IPlugin).Assembly.GetName().Name) pending.Enqueue(dependency);
            }
            foreach (var handle in reader.MethodDefinitions)
            {
                var method = reader.GetMethodDefinition(handle);
                if ((method.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) == 0) continue;
                var module = method.GetImport().Module;
                if (module.IsNil) continue;
                var name = reader.GetString(reader.GetModuleReference(module).Name);
                if (name != Path.GetFileName(name) || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) continue;
                foreach (var candidate in new[] { name, Path.HasExtension(name) ? name : name + ".dll" }.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var native = Path.Combine(root, candidate); if (File.Exists(native)) Add(native);
                }
            }
        }
        // Generic plugin.json/signature/config in a shared legacy directory may belong
        // to a sibling plugin. Only entry-specific runtime descriptors are imported.
        return files.OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal).ToImmutableArray();
    }

    internal static string ComputeAuthorizationFingerprint(PluginMetadata metadata, string payloadFingerprint)
    {
        if (payloadFingerprint.Length != 64 || !payloadFingerprint.All(Uri.IsHexDigit))
            throw new InvalidDataException("插件内容指纹无效。");
        // InstanceId is deliberately included: independent copies cannot reuse grants.
        var value = JsonSerializer.Serialize(new
        {
            Policy = 4, metadata.DeclaredId, metadata.InstanceId, metadata.Version,
            Permissions = metadata.Permissions.OrderBy(permission => permission, StringComparer.Ordinal).ToArray(),
            Payload = payloadFingerprint.ToUpperInvariant()
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    internal static void RequirePhysicalPath(string path, bool allowMissing = false)
    {
        var ancestors = new Stack<string>();
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current)) ancestors.Push(current);
        while (ancestors.TryPop(out var part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("插件授权校验不接受文件链接或目录联接。");
            }
            catch (FileNotFoundException) when (allowMissing) { }
            catch (DirectoryNotFoundException) when (allowMissing) { }
        }
    }
}
