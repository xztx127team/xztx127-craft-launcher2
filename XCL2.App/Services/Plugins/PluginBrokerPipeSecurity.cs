using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace XCL2.App.Services.Plugins;

/// <summary>A local-only broker endpoint. The package SID ACL supplements, never replaces, kernel PID + session-token authentication.</summary>
internal static class PluginBrokerPipeSecurity
{
    // NamedPipeClientStream(InOut) requests GENERIC_READ | GENERIC_WRITE. Their
    // mapping includes 0x4 (also FILE_CREATE_PIPE_INSTANCE), so stripping it makes
    // standard .NET/EXE clients fail. The grant is to this package SID only; a
    // single first-instance pipe plus kernel PID/session authentication owns it.
    internal const uint PackageClientAccess = 0x0012019f;
    internal static NamedPipeServerStream Create(string name, string? appContainerSid)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("插件隔离通信需要 Windows。");
        if (!name.StartsWith("LOCAL\\XCL2.plugin.", StringComparison.Ordinal) || name.Length > 180)
            throw new ArgumentException("插件通信名称无效。", nameof(name));
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User?.Value ?? throw new InvalidOperationException("无法确认当前 Windows 用户。");
        var packageAce = "";
        if (appContainerSid != null)
        {
            var sid = new SecurityIdentifier(appContainerSid).Value;
            if (!sid.StartsWith("S-1-15-2-", StringComparison.Ordinal)) throw new ArgumentException("无效的 AppContainer 身份。");
            packageAce = "(A;;0x" + PackageClientAccess.ToString("x", System.Globalization.CultureInfo.InvariantCulture) + ";;;" + sid + ")";
        }
        var sddl = "D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;" + user + ")" + packageAce + "S:(ML;;NW;;;LW)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out var descriptor, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法设置插件通信访问控制。");
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            var handle = CreateNamedPipeW(@"\\.\pipe\" + name,
                0x00000003 | 0x40000000 | 0x00080000, // duplex, overlapped, first instance
                0x00000008, // byte stream, blocking/overlapped I/O, reject remote clients
                1, 65536, 65536, 0, ref attributes);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error(); handle.Dispose();
                throw new Win32Exception(error, "无法创建插件隔离通信管道。");
            }
            try { return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); }
            catch { handle.Dispose(); throw; }
        }
        finally { LocalFree(descriptor); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { internal int Length; internal nint Descriptor; [MarshalAs(UnmanagedType.Bool)] internal bool Inherit; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out nint descriptor, out uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances, uint outputSize, uint inputSize, uint timeout, ref SecurityAttributes attributes);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
}
