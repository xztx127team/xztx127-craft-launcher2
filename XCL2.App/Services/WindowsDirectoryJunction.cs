using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace XCL2.App.Services;

internal interface IInstanceDirectoryLinks
{
    string? Target(string path);
    void Create(string path, string target);
    void Remove(string path);
}

/// <summary>NTFS mount-point junctions. Never launches cmd, follows unknown tags, or deletes recursively.</summary>
internal sealed class WindowsDirectoryJunction : IInstanceDirectoryLinks
{
    private const uint MountPointTag = 0xA0000003;
    private const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    public string? Target(string path)
    {
        var attributes = InstanceDirectoryPathSafety.Attributes(path);
        if (attributes == null || (attributes.Value & FileAttributes.ReparsePoint) == 0) return null;
        RequireWindows();
        using var handle = Open(path, 0);
        var buffer = new byte[16384];
        if (!DeviceIoControl(handle, 0x000900A8, null, 0, buffer, (uint)buffer.Length, out var returned, IntPtr.Zero)) ThrowLastError(path);
        if (returned < 16 || BitConverter.ToUInt32(buffer, 0) != MountPointTag) throw new IOException("只允许启动器管理的目录联接：" + path);
        int offset = 16 + BitConverter.ToUInt16(buffer, 8), length = BitConverter.ToUInt16(buffer, 10);
        if ((length & 1) != 0 || offset + length > returned) throw new IOException("目录联接数据损坏：" + path);
        var target = Encoding.Unicode.GetString(buffer, offset, length);
        if (!target.StartsWith(@"\??\", StringComparison.Ordinal)) throw new IOException("不支持的目录联接目标：" + path);
        target = target[4..];
        RequireLocalTarget(target);
        return Path.GetFullPath(target);
    }

    public void Create(string path, string target)
    {
        RequireWindows(); target = Path.GetFullPath(target); RequireLocalTarget(target);
        if (InstanceDirectoryPathSafety.Attributes(path) != null) throw new IOException("联接位置已存在：" + path);
        var placeholder = Path.Combine(Path.GetDirectoryName(path)!, ".xcl2-junction-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(placeholder);
        try { Directory.Move(placeholder, path); }
        finally { if (Directory.Exists(placeholder)) Directory.Delete(placeholder, recursive: false); }
        try
        {
            using var handle = Open(path, 0x40000000);
            var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
            var printable = Encoding.Unicode.GetBytes(target);
            var buffer = new byte[16 + substitute.Length + 2 + printable.Length + 2];
            if (buffer.Length > 16384) throw new PathTooLongException(path);
            BitConverter.GetBytes(MountPointTag).CopyTo(buffer, 0);
            BitConverter.GetBytes(checked((ushort)(buffer.Length - 8))).CopyTo(buffer, 4);
            BitConverter.GetBytes(checked((ushort)substitute.Length)).CopyTo(buffer, 10);
            BitConverter.GetBytes(checked((ushort)(substitute.Length + 2))).CopyTo(buffer, 12);
            BitConverter.GetBytes(checked((ushort)printable.Length)).CopyTo(buffer, 14);
            substitute.CopyTo(buffer, 16); printable.CopyTo(buffer, 18 + substitute.Length);
            if (!DeviceIoControl(handle, 0x000900A4, buffer, (uint)buffer.Length, null, 0, out _, IntPtr.Zero)) ThrowLastError(path);
        }
        catch
        {
            // Remove only the empty directory/junction created by this call, never its target.
            try { Directory.Delete(path, recursive: false); } catch { }
            throw;
        }
    }
    public void Remove(string path) => Directory.Delete(path, recursive: false);
    private static void RequireWindows()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("共享目录映射需要 Windows NTFS 目录联接支持。");
    }
    private static void RequireLocalTarget(string target)
    {
        if (target.Length < 3 || !char.IsAsciiLetter(target[0]) || target[1] != ':' || target[2] != '\\')
            throw new IOException("共享目录只支持本地磁盘绝对路径，不能使用网络或设备路径。");
    }
    private static SafeFileHandle Open(string path, uint access)
    {
        var handle = CreateFile(path, access, 7, IntPtr.Zero, 3, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error(); handle.Dispose();
            throw new IOException("打开目录联接失败：" + path, new Win32Exception(error));
        }
        return handle;
    }
    private static void ThrowLastError(string path) => throw new IOException("创建或读取目录联接失败：" + path,
        new Win32Exception(Marshal.GetLastWin32Error()));
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint sharing, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[]? input, uint inputSize,
        [Out] byte[]? output, uint outputSize, out uint returned, IntPtr overlapped);
}
