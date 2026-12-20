using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace XCL2.App.Services;

public sealed record KnownWindowInfo(IntPtr Handle, int Pid, string Title, string ProcessName, bool IsForeground)
{
    internal bool UsesProcessTitle { get; init; }
    internal uint ThreadId { get; init; }
    internal string WindowClass { get; init; } = "";
}

/// <summary>Visible top-level application windows; discovery never registers or controls a process.</summary>
public static class KnownWindowCatalog
{
    private delegate bool EnumWindowProc(IntPtr hwnd, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder title, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr capacity, StringBuilder text,
        uint flags, uint timeout, out IntPtr result);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    public static IReadOnlyList<KnownWindowInfo> Read() => Read(includeUntitledApps: false);

    internal static IReadOnlyList<KnownWindowInfo> Read(bool includeUntitledApps, bool allApplicationWindows = false)
    {
        var result = new List<KnownWindowInfo>();
        var foreground = GetForegroundWindow();
        var processes = new Dictionary<int, string>();
        var mainWindows = new Dictionary<int, IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (IsCloaked(hwnd)) return true;
            var thread = GetWindowThreadProcessId(hwnd, out var rawPid);
            if (rawPid == 0 || rawPid > int.MaxValue) return true;
            var pid = (int)rawPid;
            var windowClass = new StringBuilder(256);
            GetClassName(hwnd, windowClass, windowClass.Capacity);
            string className = windowClass.ToString();
            var title = new StringBuilder(2048);
            if (pid == Environment.ProcessId)
            {
                // GetWindowText sends an unbounded WM_GETTEXT to windows in our process,
                // including an embedded JVM whose render thread may have stopped responding.
                if (SendMessageTimeout(hwnd, 0x000D, (IntPtr)title.Capacity, title, 0x0022, 100, out var copied) == IntPtr.Zero) return true;
            }
            else GetWindowText(hwnd, title, title.Capacity);
            string caption = title.ToString();
            bool untitled = string.IsNullOrWhiteSpace(caption);
            if (untitled && (!includeUntitledApps || (!allApplicationWindows && !CanListUntitled(hwnd, pid, className, mainWindows)))) return true;
            if (!processes.TryGetValue(pid, out var name))
            {
                try { using var process = Process.GetProcessById(pid); name = process.ProcessName; }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { name = $"PID {pid}"; }
                processes[pid] = name;
            }
            result.Add(new(hwnd, pid, untitled ? name : caption, name, hwnd == foreground)
                { ThreadId = thread, WindowClass = className, UsesProcessTitle = untitled });
            return true;
        }, IntPtr.Zero);
        return result.OrderByDescending(w => w.IsForeground).ThenBy(w => w.ProcessName, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Title).ToList();
    }

    private static bool CanListUntitled(IntPtr hwnd, int pid, string className, Dictionary<int, IntPtr> mainWindows)
    {
        if (className.Length == 0 || IsShellWindowClass(className) || IsIconic(hwnd) ||
            GetWindow(hwnd, 4) != IntPtr.Zero || (GetWindowLong(hwnd, -20) & (0x80 | 0x08000000)) != 0)
            return false; // GW_OWNER, WS_EX_TOOLWINDOW, WS_EX_NOACTIVATE
        if (!GetClientRect(hwnd, out var area) || area.Right - area.Left < 32 || area.Bottom - area.Top < 32)
            return false;
        // A render window can coexist with an unrelated splash screen in the same process.
        if (WindowTitlePolicy.IsGameWindowClass(className)) return true;
        if (!mainWindows.TryGetValue(pid, out var main))
        {
            try { using var process = Process.GetProcessById(pid); main = process.MainWindowHandle; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { main = IntPtr.Zero; }
            mainWindows[pid] = main;
        }
        return hwnd == main;
    }

    internal static bool IsShellWindowClass(string className) =>
        className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "#32768" or "tooltips_class32";

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);

    private static bool IsCloaked(IntPtr hwnd)
    {
        // DWMWA_CLOAKED begins with Windows 8. Older desktops use ordinary visibility.
        if (!WindowsCompatibilityService.Current.IsAtLeast(6, 2)) return false;
        try { return DwmGetWindowAttribute(hwnd, 14, out var value, sizeof(int)) == 0 && value != 0; }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }
}
