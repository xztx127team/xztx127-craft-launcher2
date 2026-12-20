using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace XCL2.App.Services.Plugins;

/// <summary>Owns isolated copies only. Source installation and launcher ACLs are never modified.</summary>
internal sealed class PluginSandboxWorkspace : IDisposable
{
    internal string RunDirectory { get; }
    internal string PayloadDirectory { get; }
    internal string? HostDirectory { get; }
    internal string StateDirectory { get; }
    internal string DataDirectory { get; }
    internal string ConfigDirectory { get; }
    internal string TempDirectory { get; }
    internal string ProfileName { get; }
    internal string AppContainerSid { get; }
    private int _disposed;
    private const long MaximumCopiedBytes = 4L * 1024 * 1024 * 1024;
    private const int MaximumCopiedFiles = 100000;

    private PluginSandboxWorkspace(string run, string state, string profile, string sid, bool hasHost)
    {
        RunDirectory = run; StateDirectory = state; ProfileName = profile; AppContainerSid = sid;
        PayloadDirectory = Path.Combine(run, "payload"); HostDirectory = hasHost ? Path.Combine(run, "host") : null;
        DataDirectory = Path.Combine(state, "data"); ConfigDirectory = Path.Combine(state, "config");
        TempDirectory = Path.Combine(state, "temp");
    }

    internal static PluginSandboxWorkspace Prepare(string sandboxRoot, string pluginIdentity,
        string packageDirectory, string? hostDirectory = null, bool deviceMode = false, string? looseEntry = null)
    {
        if (!PluginSandboxNative.IsSupported)
            throw new PlatformNotSupportedException("Windows AppContainer 沙盒不可用；插件不会直接运行。");
        sandboxRoot = Path.GetFullPath(sandboxRoot); packageDirectory = Path.GetFullPath(packageDirectory);
        if (hostDirectory != null) hostDirectory = Path.GetFullPath(hostDirectory);
        RequireNoLinks(sandboxRoot); RequireNoLinks(packageDirectory);
        if (!Directory.Exists(packageDirectory)) throw new DirectoryNotFoundException("插件安装目录不存在。");
        if (IsWithin(packageDirectory, sandboxRoot) || IsWithin(sandboxRoot, packageDirectory))
            throw new InvalidDataException("插件安装目录与沙盒目录不能互相包含。");
        if (hostDirectory != null)
        {
            RequireNoLinks(hostDirectory);
            if (!Directory.Exists(hostDirectory)) throw new DirectoryNotFoundException("启动器部署目录不存在。");
            // A portable launcher may contain its sandbox root; the controlled bundle
            // selector below never descends into arbitrary folders such as Plugins/data.
            if (IsWithin(sandboxRoot, hostDirectory))
                throw new InvalidDataException("不能把已有沙盒目录作为启动器部署来源。");
        }
        var profile = PluginSandboxNative.ProfileName(sandboxRoot, pluginIdentity);
        var sid = deviceMode ? "" : PluginSandboxNative.EnsureProfile(profile);
        var key = profile["XCL2.Plugin.".Length..];
        var run = Path.Combine(sandboxRoot, "runs", key, Guid.NewGuid().ToString("N"));
        var state = Path.Combine(sandboxRoot, "state", key);
        var workspace = new PluginSandboxWorkspace(run, state, profile, sid, hostDirectory != null);
        try
        {
            Directory.CreateDirectory(run); RequireNoLinks(run);
            CopyPayload(packageDirectory, workspace.PayloadDirectory, looseEntry);
            if (hostDirectory != null) CopyHostBundle(hostDirectory, workspace.HostDirectory!);
            foreach (var directory in new[] { state, workspace.DataDirectory, workspace.ConfigDirectory, workspace.TempDirectory })
            {
                RequireNoLinks(directory); Directory.CreateDirectory(directory); RequireNoLinks(directory);
            }
            // Restrict the copied executable tree to read/execute. Existing data stays
            // persistent, but only this package SID receives access to its own state.
            SetTreeAccess(run, deviceMode ? null : sid, writable: false);
            SetTreeAccess(state, deviceMode ? null : sid, writable: false);
            SetTreeAccess(workspace.DataDirectory, deviceMode ? null : sid, writable: true);
            SetTreeAccess(workspace.ConfigDirectory, deviceMode ? null : sid, writable: true);
            SetTreeAccess(workspace.TempDirectory, deviceMode ? null : sid, writable: true);
            return workspace;
        }
        catch { workspace.Dispose(); throw; }
    }

    internal void EnsureActive()
    { if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(PluginSandboxWorkspace)); }

    internal void RequireReadOnlyExecutable(string path)
    {
        EnsureActive(); RequireNoLinks(path);
        if (!IsWithin(PayloadDirectory, path) && (HostDirectory == null || !IsWithin(HostDirectory, path)))
            throw new InvalidDataException("沙盒只能执行本次隔离副本中的程序，不能执行原安装路径或可写数据目录里的程序。");
    }

    internal static bool IsWithin(string root, string path)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); path = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(root, Path.TrimEndingDirectorySeparator(path), comparison) ||
            path.StartsWith(root + Path.DirectorySeparatorChar, comparison);
    }

    internal static void RequireNoLinks(string path)
    {
        var ancestors = new Stack<string>();
        for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            ancestors.Push(current);
        while (ancestors.TryPop(out var current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("插件沙盒路径不能包含符号链接或目录联接：" + current);
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
        }
    }

    internal static void CopyHostBundle(string source, string destination)
    {
        source = Path.GetFullPath(source); destination = Path.GetFullPath(destination);
        RequireNoLinks(source); RequireNoLinks(destination);
        if (IsWithin(destination, source))
            throw new InvalidDataException("宿主部署来源不能位于待创建的副本内。");
        if (IsWithin(source, destination))
        {
            var first = Path.GetRelativePath(source, destination).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (first.Equals("runtimes", StringComparison.OrdinalIgnoreCase) || CultureFolder.IsMatch(first))
                throw new InvalidDataException("沙盒副本不能放进宿主运行库或语言资源目录。");
        }
        var files = new List<(string Source, string Relative)>();
        long bytes = 0;
        void Add(string file)
        {
            RequireNoLinks(file); var relative = Path.GetRelativePath(source, file);
            if (!IsHostBundleFile(relative)) return;
            bytes = checked(bytes + new FileInfo(file).Length);
            if (bytes > MaximumCopiedBytes || files.Count >= MaximumCopiedFiles)
                throw new InvalidDataException("插件宿主部署副本超过大小或文件数量限制。");
            files.Add((file, relative));
        }
        foreach (var file in Directory.EnumerateFiles(source)) Add(file);
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (name.Equals("runtimes", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var file in EnumerateSafeFiles(directory)) Add(file);
            }
            else if (CultureFolder.IsMatch(name))
            {
                RequireNoLinks(directory);
                foreach (var file in Directory.EnumerateFiles(directory)) Add(file);
            }
        }
        if (files.Count == 0) throw new InvalidDataException("部署目录没有可复制的插件宿主程序。");
        Directory.CreateDirectory(destination);
        foreach (var file in files)
        {
            var target = Path.Combine(destination, file.Relative);
            RequireNoLinks(file.Source); RequireNoLinks(target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file.Source, target, overwrite: false);
        }
    }

    private static readonly Regex CultureFolder = new(@"\A[a-z]{2,3}(?:-[A-Za-z0-9]{2,8})*\z", RegexOptions.CultureInvariant);
    internal static bool IsHostBundleFile(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':')) return false;
        var parts = relative.Replace('\\', '/').Split('/');
        if (parts.Any(p => p.Length == 0 || p is "." or "..")) return false;
        var name = parts[^1];
        var executable = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        if (parts.Length == 1) return executable || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase);
        if (parts[0].Equals("runtimes", StringComparison.OrdinalIgnoreCase)) return executable;
        return parts.Length == 2 && CultureFolder.IsMatch(parts[0]) && name.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase);
    }

    private static void CopyPayload(string source, string destination, string? looseEntry)
    {
        long bytes = 0; var count = 0;
        Directory.CreateDirectory(destination);
        IEnumerable<string> files = looseEntry == null ? EnumerateSafeFiles(source)
            : PluginAuthorizationPolicy.GetLoosePayloadFiles(looseEntry);
        foreach (var file in files)
        {
            bytes = checked(bytes + new FileInfo(file).Length);
            if (bytes > MaximumCopiedBytes || ++count > MaximumCopiedFiles)
                throw new InvalidDataException("插件文件超过沙盒副本的大小或数量限制。");
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            RequireNoLinks(file); RequireNoLinks(target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: false);
        }
    }

    private static IEnumerable<string> EnumerateSafeFiles(string root) =>
        EnumerateSafeEntries(root).Where(path => (File.GetAttributes(path) & FileAttributes.Directory) == 0);

    private static IEnumerable<string> EnumerateSafeEntries(string root)
    {
        var pending = new Stack<(string Directory, int Depth)>(); pending.Push((root, 0));
        var count = 0;
        while (pending.TryPop(out var current))
        {
            var directory = current.Directory;
            if (current.Depth > 64) throw new InvalidDataException("插件目录嵌套超过限制。");
            RequireNoLinks(directory);
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                if (++count > MaximumCopiedFiles) throw new InvalidDataException("插件目录项目数量超过限制。");
                RequireNoLinks(entry);
                if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0) pending.Push((entry, current.Depth + 1));
                yield return entry;
            }
        }
    }

    internal static string SnapshotDataImage(string sourceRoot, string source, string brokerDirectory)
    {
        RequireNoLinks(source);
        using var handle = File.OpenHandle(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!GetFileInformationByHandle(handle, out var information) || information.NumberOfLinks != 1)
            throw new InvalidDataException("插件图片必须是独立的普通文件。");
        var buffer = new StringBuilder(32768);
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity) throw new IOException("无法验证插件图片的实际路径。");
        var resolved = buffer.ToString();
        if (resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) resolved = @"\\" + resolved[8..];
        else if (resolved.StartsWith(@"\\?\", StringComparison.Ordinal)) resolved = resolved[4..];
        // Compare the open handle's final path, not a second path lookup. A plugin
        // replacing a junction between validation and open cannot redirect this copy.
        if (!IsWithin(sourceRoot, resolved) || !Path.GetFullPath(source).Equals(Path.GetFullPath(resolved), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("插件图片路径在读取期间发生变化。");
        using var input = new FileStream(handle, FileAccess.Read);
        if (input.Length > 32L * 1024 * 1024) throw new InvalidDataException("插件图片超过 32 MiB。");
        var directory = Path.Combine(brokerDirectory, "image-snapshots");
        RequireNoLinks(directory); Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            string hash;
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                input.CopyTo(output); output.Position = 0;
                hash = Convert.ToHexString(SHA256.HashData(output));
            }
            var destination = Path.Combine(directory, hash + Path.GetExtension(source).ToLowerInvariant());
            if (!File.Exists(destination)) File.Move(temporary, destination);
            return destination;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static void PrepareBrokerDirectory(string directory)
    {
        RequireNoLinks(directory);
        Directory.CreateDirectory(directory);
        // No package SID, no ALL APPLICATION PACKAGES and a medium integrity
        // label: even a guessed path cannot expose journal/staging files.
        SetTreeAccess(directory, null, writable: false);
    }

    private static void SetTreeAccess(string root, string? packageSid, bool writable)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var userSid = identity.User?.Value ?? throw new InvalidOperationException("无法取得当前 Windows 用户身份。");
        // Inspect every path before the ACL API may propagate inheritable ACEs.
        // A pre-existing link in the writable state is rejected, never traversed.
        var entries = EnumerateSafeEntries(root).ToArray();
        var files = entries.Where(path => (File.GetAttributes(path) & FileAttributes.Directory) == 0).ToArray();
        var directories = entries.Where(path => (File.GetAttributes(path) & FileAttributes.Directory) != 0).Prepend(root);
        // ACLs belong to the underlying file, not each hard link. Refuse every
        // pre-existing hard link before an inheritable directory ACL can propagate.
        foreach (var file in files) RequireSingleFileLink(file);
        foreach (var directory in directories.OrderBy(path => path.Length)) SetAccess(directory, packageSid, userSid, writable, isDirectory: true);
        foreach (var file in files) SetAccess(file, packageSid, userSid, writable, isDirectory: false);
    }

    private static void SetAccess(string path, string? packageSid, string userSid, bool writable, bool isDirectory)
    {
        RequireNoLinks(path);
        // The package may modify its data, but never rewrite its ACL/owner. FA for the
        // package would permit it to grant another package access to this state tree.
        var inheritance = isDirectory ? "OICI" : "";
        var access = writable ? "0x001301bf" : "FRFX"; // Modify (no WRITE_DAC/WRITE_OWNER) / read+execute
        var packageAce = packageSid == null ? "" : "(A;" + inheritance + ";" + access + ";;;" + packageSid + ")";
        var labelLevel = packageSid == null ? "ME" : "LW";
        var descriptorText = "D:P(A;" + inheritance + ";FA;;;SY)(A;" + inheritance + ";FA;;;BA)(A;" + inheritance +
            ";FA;;;" + userSid + ")" + packageAce + "S:(ML;" + inheritance + ";NW;;;" + labelLevel + ")";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(descriptorText, 1, out var descriptor, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法创建插件沙盒目录权限。");
        try
        {
            if (!GetSecurityDescriptorDacl(descriptor, out var present, out var dacl, out _) || !present || dacl == 0 ||
                !GetSecurityDescriptorSacl(descriptor, out var labelPresent, out var label, out _) || !labelPresent || label == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "插件沙盒安全描述符不完整。");
            // LABEL_SECURITY_INFORMATION is sufficient for lowering a newly owned
            // object's label; no SeSecurityPrivilege/SYSTEM elevation is requested.
            var error = SetNamedSecurityInfo(path, 1, 0x80000000u | 0x00000004u | 0x00000010u, 0, 0, dacl, label);
            if (error != 0) throw new Win32Exception((int)error, "无法设置插件专有目录权限；未修改原安装目录。");
        }
        finally { LocalFree(descriptor); }
    }

    internal static void RequireSingleFileLink(string path)
    {
        RequireNoLinks(path);
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (!GetFileInformationByHandle(file, out var information))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法验证插件文件的硬链接状态。");
        if (information.NumberOfLinks != 1)
            throw new InvalidDataException("插件沙盒数据不能包含硬链接；未更改该文件的权限：" + path);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // The caller disposes the process/job first. Do not follow links even during cleanup.
        try
        {
            RequireNoLinks(RunDirectory);
            if (!Directory.Exists(RunDirectory)) return;
            _ = EnumerateSafeFiles(RunDirectory).ToArray();
            Directory.Delete(RunDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, uint revision, out nint descriptor, out uint size);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetSecurityDescriptorDacl(nint descriptor, [MarshalAs(UnmanagedType.Bool)] out bool present, out nint dacl, [MarshalAs(UnmanagedType.Bool)] out bool defaulted);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetSecurityDescriptorSacl(nint descriptor, [MarshalAs(UnmanagedType.Bool)] out bool present, out nint sacl, [MarshalAs(UnmanagedType.Bool)] out bool defaulted);
    [DllImport("advapi32.dll", EntryPoint = "SetNamedSecurityInfoW", CharSet = CharSet.Unicode)] private static extern uint SetNamedSecurityInfo(string name, uint objectType, uint information, nint owner, nint group, nint dacl, nint sacl);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
    [StructLayout(LayoutKind.Sequential)] private struct ByHandleFileInformation
    {
        internal uint FileAttributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        internal uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }
    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);
}
