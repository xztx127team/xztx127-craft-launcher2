using System.Diagnostics;
using System.Runtime.InteropServices;

namespace XCL2.App.Services;

/// <summary>Proves ownership from the listener PID and actual process ancestry, never from an executable name.</summary>
internal static class TerracottaProcessOwnership
{
    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRow
    {
        public uint State, LocalAddress, LocalPort, RemoteAddress, RemotePort, ProcessId;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct TcpTable { public uint Count; public TcpRow First; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public UIntPtr DefaultHeap;
        public uint ModuleId, Threads, ParentProcessId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref uint size, [MarshalAs(UnmanagedType.Bool)] bool sort,
        uint addressFamily, uint tableClass, uint reserved);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);

    internal static int? ListenerProcessId(Uri endpoint)
    {
        TerracottaProtocol.ValidateEndpoint(endpoint);
        if (!OperatingSystem.IsWindows()) return null;
        uint size = 0;
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var buffer = size == 0 ? IntPtr.Zero : Marshal.AllocHGlobal(checked((int)size));
                try
                {
                    var capacity = size;
                    var result = GetExtendedTcpTable(buffer, ref size, false, 2, 3, 0);
                    if (result == 122) { if (size > 16 * 1024 * 1024) return null; continue; }
                    if (result != 0 || buffer == IntPtr.Zero) return null;
                    var first = Marshal.OffsetOf<TcpTable>(nameof(TcpTable.First)).ToInt32();
                    var stride = Marshal.SizeOf<TcpRow>();
                    var count = Marshal.ReadInt32(buffer);
                    if (count < 0 || first + (long)count * stride > capacity) return null;
                    for (var index = 0; index < count; index++)
                    {
                        var row = Marshal.PtrToStructure<TcpRow>(IntPtr.Add(buffer, first + index * stride));
                        var port = ((row.LocalPort & 255) << 8) | ((row.LocalPort >> 8) & 255);
                        if (row.State == 2 && port == endpoint.Port && row.LocalAddress is 0 or 0x0100007f)
                            return checked((int)row.ProcessId);
                    }
                    return null;
                }
                finally { if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OverflowException or DllNotFoundException or EntryPointNotFoundException) { }
        return null;
    }

    internal static bool IsCurrentListener(Process process, Uri endpoint)
    {
        try { return !process.HasExited && ListenerProcessId(endpoint) == process.Id; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    internal static Process? FindOwnedListener(Uri endpoint, IEnumerable<Process> launchRoots)
    {
        var pid = ListenerProcessId(endpoint);
        if (pid == null) return null;
        Process? listener = null;
        try
        {
            listener = Process.GetProcessById(pid.Value);
            _ = listener.Handle; // Retain process identity while the session is tracked.
            var born = listener.StartTime.ToUniversalTime();
            var parents = ReadParents();
            foreach (var root in launchRoots)
            {
                try
                {
                    // A retained root handle prevents PID reuse from becoming an ownership claim.
                    _ = root.Handle;
                    if (born < root.StartTime.ToUniversalTime()) continue;
                    var current = pid.Value;
                    var visited = new HashSet<int>();
                    while (visited.Add(current))
                    {
                        if (current == root.Id) { var owned = listener; listener = null; return owned; }
                        if (!parents.TryGetValue(current, out current) || current == 0) break;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or
            DllNotFoundException or EntryPointNotFoundException or NotSupportedException) { }
        finally { listener?.Dispose(); }
        return null;
    }

    private static Dictionary<int, int> ReadParents()
    {
        var result = new Dictionary<int, int>();
        var handle = CreateToolhelp32Snapshot(2, 0);
        if (handle == new IntPtr(-1)) return result;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>(), Executable = "" };
            if (Process32FirstW(handle, ref entry))
                do { result[(int)entry.ProcessId] = (int)entry.ParentProcessId; } while (Process32NextW(handle, ref entry));
        }
        finally { CloseHandle(handle); }
        return result;
    }
}
