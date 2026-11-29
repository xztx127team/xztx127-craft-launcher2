using System.Runtime.InteropServices;
using System.Text;

namespace XCL2.App.Services;

internal sealed class NativeGameWindowTitles : IGameWindowTitles
{
    private const uint WmGetText = 0x000D, WmSetText = 0x000C;
    private const uint TimeoutFlags = 0x0001 | 0x0002 | 0x0020; // BLOCK | ABORTIFHUNG | ERRORONEXIT
    private const uint TimeoutMilliseconds = 200;

    public IntPtr Find(int pid, IntPtr preferred)
    {
        if (!OperatingSystem.IsWindows() || pid <= 0) return IntPtr.Zero;
        if (preferred != IntPtr.Zero && IsGameWindow(preferred, pid) && IsWindowVisible(preferred)) return preferred;
        var render = TouchGameWindow.Find(pid, preferred);
        if (render != IntPtr.Zero && IsGameWindow(render, pid)) return render;
        // Older applet-era Minecraft uses a SunAwtFrame. AWT dialogs/other Java frames
        // are not candidates: require the Minecraft caption before the first write.
        var awt = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || !IsGameWindow(window, pid)) return true;
            var name = new StringBuilder(256);
            if (GetClassName(window, name, name.Capacity) <= 0 || name.ToString() != "SunAwtFrame" ||
                !TryRead(window, pid, out var title) || !title.StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase)) return true;
            awt = window;
            return false;
        }, IntPtr.Zero);
        return awt;
    }
    public bool IsGameWindow(IntPtr window, int pid)
    {
        if (!OperatingSystem.IsWindows() || window == IntPtr.Zero || pid <= 0 || !IsWindow(window)) return false;
        if (GetWindowThreadProcessId(window, out var owner) == 0 || owner != (uint)pid) return false;
        if (GetAncestor(window, 2) != window || (GetWindowLong(window, -20) & 0x00000080) != 0) return false;
        var name = new StringBuilder(256);
        return GetClassName(window, name, name.Capacity) > 0 && WindowTitlePolicy.IsGameWindowClass(name.ToString());
    }
    public bool TryRead(IntPtr window, int pid, out string title)
    {
        title = "";
        if (!IsGameWindow(window, pid)) return false;
        var buffer = new StringBuilder(4096);
        // Both messages are system messages (< WM_USER) and use USER32 marshalling.
        // Calls run on the controller worker, with a finite timeout even for embedded JVM windows.
        if (SendMessageTimeoutRead(window, WmGetText, (IntPtr)buffer.Capacity, buffer,
                TimeoutFlags, TimeoutMilliseconds, out var length) == IntPtr.Zero ||
            length.ToInt64() >= buffer.Capacity - 1 || !IsGameWindow(window, pid)) return false;
        title = buffer.ToString();
        return true;
    }
    public bool TryWrite(IntPtr window, int pid, string title)
    {
        if (!IsGameWindow(window, pid)) return false;
        return SendMessageTimeoutWrite(window, WmSetText, IntPtr.Zero, title,
            TimeoutFlags, TimeoutMilliseconds, out var result) != IntPtr.Zero && result != IntPtr.Zero;
    }

    private delegate bool EnumWindowProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int maximum);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeoutRead(IntPtr window, uint message, IntPtr parameter, StringBuilder text,
        uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeoutWrite(IntPtr window, uint message, IntPtr parameter, string text,
        uint flags, uint timeout, out IntPtr result);
}
