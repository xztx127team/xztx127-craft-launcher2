using System.Runtime.InteropServices;
using System.Text;

namespace XCL2.App.Services;

public sealed record CaptureWindow(IntPtr Handle, uint ProcessId, string Title)
{
    public override string ToString() => $"{Title}（PID {ProcessId}）";
}

internal static class CaptureNative
{
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    internal static void MakePassive(IntPtr hwnd) => SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x08000000 | 0x20 | 0x80);
    internal static bool Matches(CaptureWindow window)
    {
        if (!IsWindow(window.Handle)) return false;
        GetWindowThreadProcessId(window.Handle, out var pid);
        return pid == window.ProcessId;
    }
    internal static IReadOnlyList<CaptureWindow> Windows()
    {
        var windows = new List<CaptureWindow>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var title = new StringBuilder(512); GetWindowText(hwnd, title, title.Capacity);
            GetWindowThreadProcessId(hwnd, out var pid);
            if (title.Length > 0 && pid != Environment.ProcessId) windows.Add(new(hwnd, pid, title.ToString()));
            return true;
        }, IntPtr.Zero);
        return windows.OrderBy(w => w.Title).ToArray();
    }
}
