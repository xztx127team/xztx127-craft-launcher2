using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace XCL2.App.Services;

internal enum WindowPinMode { Off, On, Forced, Blocked }
internal enum WindowPinResult { Applied, Gone, Denied, Failed }

/// <summary>UI-thread registry for explicit HWND selections and opt-in, owned Java game sessions.</summary>
internal static partial class WindowPinService
{
    internal sealed record Pin(KnownWindowInfo Target, bool PreviouslyOnTop, string? GameSession, bool KeepUnpinned = false);
    private static readonly Dictionary<IntPtr, Pin> Pins = new();
    private static readonly HashSet<IntPtr> Pending = new();
    private static readonly Dictionary<IntPtr,Broker> Brokers = new();
    private static void ReleaseBroker(IntPtr hwnd)
    {
        if (Brokers.Remove(hwnd,out var process)) process.Dispose();
    }
    internal static event Action<KnownWindowInfo>? ManualChoice;
    private static Window? _owner;
    private const int ExtendedStyle = -20, TopmostStyle = 8;

    public static IReadOnlyList<KnownWindowInfo> ReadWindows(bool includeLauncher = false, bool includeMinimized = false) =>
        KnownWindowCatalog.Read(includeUntitledApps: true, allApplicationWindows: true).Where(window => (includeMinimized || !IsIconic(window.Handle)) &&
            !KnownWindowCatalog.IsShellWindowClass(window.WindowClass) &&
            (includeLauncher || window.Pid != Environment.ProcessId || WindowTitlePolicy.IsGameWindowClass(window.WindowClass))).ToArray();

    public static WindowPinMode GetMode(KnownWindowInfo window)
    {
        if (!IsSameWindow(window)) return WindowPinMode.Off;
        if (Pins.TryGetValue(window.Handle, out var pin) && IsSameWindow(pin.Target)) return pin.KeepUnpinned ? WindowPinMode.Blocked : WindowPinMode.Forced;
        return IsOnTop(window.Handle) ? WindowPinMode.On : WindowPinMode.Off;
    }

    public static async Task<WindowPinResult> ApplyAsync(KnownWindowInfo window, WindowPinMode mode, bool remember = false, bool elevate = false)
    {
        if (_owner == null || !IsSameWindow(window) || !IsWindowVisible(window.Handle))
            return WindowPinResult.Gone;
        _owner.Dispatcher.VerifyAccess();
        if (!Pending.Add(window.Handle)) return WindowPinResult.Failed;
        Broker? candidate = null;
        try
        {
            if (!Pins.TryGetValue(window.Handle, out var existing) || !IsSameWindow(existing.Target))
            {
                ReleaseBroker(window.Handle);
                Bindings.Remove(window.Handle);
                Pins.Remove(window.Handle);
            }
            var newRule = remember ? await RuleForChoiceAsync(window) : null;
            if (_owner == null || !IsSameWindow(window) || !IsWindowVisible(window.Handle)) return WindowPinResult.Gone;
            if (remember && newRule == null) return WindowPinResult.Denied;
            bool onTop = mode is WindowPinMode.On or WindowPinMode.Forced;
            bool nativeBefore = IsOnTop(window.Handle);
            bool original = nativeBefore;
            if (Pins.TryGetValue(window.Handle, out var previous) && IsSameWindow(previous.Target))
                original = previous.PreviouslyOnTop;
            var needBroker = mode == WindowPinMode.Forced && elevate && !IsElevated();
            if (needBroker && !Brokers.ContainsKey(window.Handle))
            {
                candidate = new Broker();
                if (!await candidate.StartAsync(window,nativeBefore)) return WindowPinResult.Denied;
                if (_owner == null || !IsSameWindow(window)) return WindowPinResult.Gone;
            }
            if (!needBroker && Brokers.TryGetValue(window.Handle, out var broker))
            {
                await broker.StopAsync();
                ReleaseBroker(window.Handle);
                if (_owner == null || !IsSameWindow(window)) return WindowPinResult.Gone;
            }
            if (mode == WindowPinMode.Forced || IsOnTop(window.Handle) != onTop)
            {
                if (!needBroker && !TrySetTopmost(window.Handle, onTop))
                    return Marshal.GetLastWin32Error() == 5 ? WindowPinResult.Denied : WindowPinResult.Failed;
                // ASYNCWINDOWPOS never waits on a foreign input queue. Confirm the observable result.
                for (int i = 0; i < 12 && IsSameWindow(window) && IsOnTop(window.Handle) != onTop; i++)
                    await Task.Delay(50);
                if (!IsSameWindow(window)) return WindowPinResult.Gone;
                if (_owner == null)
                {
                    if (mode is WindowPinMode.Forced or WindowPinMode.Blocked) TrySetTopmost(window.Handle, original);
                    return WindowPinResult.Gone;
                }
                if (IsOnTop(window.Handle) != onTop) return WindowPinResult.Failed;
            }
            // A saved rule can be removed while the native window request is pending.
            if (newRule is { Existing: true } && !SavedRules.Contains(newRule.Rule))
            {
                TrySetTopmost(window.Handle, original);
                return WindowPinResult.Failed;
            }
            // Commit the rule before changing the runtime registries. A failed save restores the native state.
            try { RememberChoice(window, mode, newRule); }
            catch
            {
                if (IsSameWindow(window) && nativeBefore != onTop) TrySetTopmost(window.Handle, nativeBefore);
                throw;
            }
            if (candidate != null)
            {
                Brokers[window.Handle] = candidate;
                candidate = null;
            }
            // Only change enforcement and game overrides after Windows confirms the request.
            if (mode is WindowPinMode.Forced or WindowPinMode.Blocked)
                Pins[window.Handle] = new(window, original, null, mode == WindowPinMode.Blocked);
            else Pins.Remove(window.Handle);
            if (mode == WindowPinMode.On) NormalPins[window.Handle] = window;
            else NormalPins.Remove(window.Handle);
            if (!onTop && window.Pid == Environment.ProcessId)
            {
                foreach (Window own in Application.Current.Windows)
                    if (new System.Windows.Interop.WindowInteropHelper(own).Handle == window.Handle)
                    { own.Topmost = false; break; }
            }
            ManualChoice?.Invoke(window);
            return WindowPinResult.Applied;
        }
        finally
        {
            candidate?.Dispose();
            Pending.Remove(window.Handle);
            ForcedTopmostService.Refresh();
        }
    }

    /// <summary>Called by the shared Z-order scheduler, after each tick and foreground change.</summary>
    internal static IReadOnlyList<IntPtr> ActiveWindows()
    {
        var active = new List<IntPtr>();
        foreach (var pin in Pins.Values.ToArray())
        {
            var window = pin.Target;
            if (!IsSameWindow(window))
            {
                ReleaseBroker(window.Handle);
                Pins.Remove(window.Handle);
                Bindings.Remove(window.Handle);
            }
            else if (!Pending.Contains(window.Handle) && IsWindowVisible(window.Handle) && !IsIconic(window.Handle) && !IsHungAppWindow(window.Handle))
            {
                if (!pin.KeepUnpinned) active.Add(window.Handle);
                else if (IsOnTop(window.Handle)) TrySetTopmost(window.Handle, false);
            }
        }
        foreach (var item in NormalPins.Values.ToArray())
            if (!IsSameWindow(item) || !IsOnTop(item.Handle)) NormalPins.Remove(item.Handle);
        UpdateUnpinShortcut();
        return active;
    }

    internal static bool IsBlocked(IntPtr hwnd) =>
        Pins.TryGetValue(hwnd, out var pin) && pin.KeepUnpinned && IsSameWindow(pin.Target);

    internal static bool HasForcedWindows => Pins.Count > 0 || NormalPins.Count > 0;
    internal static bool IsOnTop(IntPtr window) => (GetWindowLong(window, ExtendedStyle) & TopmostStyle) != 0;

    internal static bool TrySetTopmost(IntPtr window, bool onTop) =>
        SetWindowPos(window, new IntPtr(onTop ? -1 : -2), 0, 0, 0, 0,
            0x0001 | 0x0002 | 0x0010 | 0x0200 | 0x4000); // NOSIZE | NOMOVE | NOACTIVATE | NOOWNERZORDER | ASYNCWINDOWPOS

    private static bool IsSameWindow(KnownWindowInfo target)
    {
        uint thread = GetWindowThreadProcessId(target.Handle, out var owner);
        if (thread == 0 || thread != target.ThreadId || owner != (uint)target.Pid || target.WindowClass.Length == 0)
            return false;
        var name = new StringBuilder(256);
        return GetClassName(target.Handle, name, name.Capacity) != 0 && name.ToString() == target.WindowClass;
    }

    internal static void Initialize(Window owner)
    {
        _owner = owner;
        StartPersistence(owner);
        owner.Closed += OnClosed;
    }

    internal static Pin[] GamePins => Pins.Values.Where(p => p.GameSession != null).ToArray();

    internal static KnownWindowInfo? DescribeGameWindow(IntPtr handle, int expectedPid)
    {
        var name = new StringBuilder(256);
        uint thread = GetWindowThreadProcessId(handle, out var pid);
        if (thread == 0 || pid != (uint)expectedPid || GetClassName(handle, name, name.Capacity) == 0)
            return null;
        return new(handle, expectedPid, "", "", false) { ThreadId = thread, WindowClass = name.ToString() };
    }

    internal static void ForceGame(string session, KnownWindowInfo window)
    {
        if (Pending.Contains(window.Handle) || !IsSameWindow(window)) return;
        if (Pins.TryGetValue(window.Handle, out var current) && IsSameWindow(current.Target)) return;
        bool wasOnTop = IsOnTop(window.Handle);
        if (!wasOnTop && !TrySetTopmost(window.Handle, true)) return;
        foreach (var old in GamePins.Where(p => p.GameSession == session && p.Target.Handle != window.Handle)) Release(old);
        Pins[window.Handle] = new(window, wasOnTop, session);
        ForcedTopmostService.Refresh();
    }

    internal static void Release(Pin pin)
    {
        if (!Pins.TryGetValue(pin.Target.Handle, out var current) || !ReferenceEquals(current, pin)) return;
        ReleaseBroker(pin.Target.Handle);
        Pins.Remove(pin.Target.Handle);
        if (!pin.KeepUnpinned && IsSameWindow(pin.Target))
            TrySetTopmost(pin.Target.Handle, pin.PreviouslyOnTop);
    }

    private static void OnClosed(object? sender, EventArgs args)
    {
        if (_owner != null) _owner.Closed -= OnClosed;
        StopPersistence();
        _owner = null;
        foreach (var pin in Pins.Values.ToArray()) Release(pin);
        foreach (var hwnd in Brokers.Keys.ToArray()) ReleaseBroker(hwnd);
        ForcedTopmostService.Refresh();
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int count);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr window, IntPtr after,
        int x, int y, int width, int height, uint flags);
}
