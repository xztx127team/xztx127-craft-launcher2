using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace XCL2.App.Services;

/// <summary>Share one no-activation Z-order scheduler across launcher windows and explicit toolbox selections.</summary>
internal static class ForcedTopmostService
{
    private sealed record Entry(Window Window, Func<bool> ForceEnabled, int Priority);
    private static readonly List<Entry> Entries = new();
    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Background)
    { Interval = TimeSpan.FromMilliseconds(750) };
    private static readonly DispatcherTimer EventTimer = new(DispatcherPriority.Input)
    { Interval = TimeSpan.FromMilliseconds(33) };
    private static readonly WinEventDelegate WinEventCallback = OnWindowEvent;
    private static IntPtr _foregroundHook, _reorderHook;
    private static int _refreshQueued;
    private static bool _refreshing;
    private static readonly DependencyPropertyDescriptor TopmostDescriptor =
        DependencyPropertyDescriptor.FromProperty(Window.TopmostProperty, typeof(Window));

    static ForcedTopmostService()
    {
        Timer.Tick += (_, _) => Refresh();
        EventTimer.Tick += (_, _) =>
        {
            EventTimer.Stop();
            Interlocked.Exchange(ref _refreshQueued, 0);
            Refresh();
        };
    }

    public static void Attach(Window window, Func<bool> forceEnabled, int priority = 0)
    {
        if (Entries.Any(entry => ReferenceEquals(entry.Window, window))) return;
        var entry = new Entry(window, forceEnabled, priority);
        Entries.Add(entry);
        void Changed(object? sender, EventArgs args) => Refresh();
        void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => Refresh();
        window.SourceInitialized += Changed;
        window.StateChanged += Changed;
        window.Activated += Changed;
        window.Deactivated += Changed;
        window.IsVisibleChanged += VisibilityChanged;
        TopmostDescriptor.AddValueChanged(window, Changed);
        window.Closed += (_, _) =>
        {
            Entries.Remove(entry);
            TopmostDescriptor.RemoveValueChanged(window, Changed);
            window.SourceInitialized -= Changed;
            window.StateChanged -= Changed;
            window.Activated -= Changed;
            window.Deactivated -= Changed;
            window.IsVisibleChanged -= VisibilityChanged;
            Refresh();
        };
        Refresh();
    }

    public static void Refresh()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) { StopHooks(); Timer.Stop(); return; }
        if (!dispatcher.CheckAccess()) { QueueRefresh(); return; }
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var active = WindowPinService.ActiveWindows().Concat(Entries
                .Where(entry => entry.Window.IsVisible && entry.Window.Topmost &&
                    entry.Window.WindowState != WindowState.Minimized && entry.ForceEnabled())
                .OrderBy(entry => entry.Priority).Select(entry => new WindowInteropHelper(entry.Window).Handle))
                .Where(hwnd => hwnd != IntPtr.Zero && !WindowPinService.IsBlocked(hwnd)).Distinct().ToArray();
            if (active.Length == 0 && !WindowPinService.HasForcedWindows)
            {
                Timer.Stop();
                StopHooks();
                return;
            }
            StartHooks();
            Timer.Start();
            var managed = active.ToHashSet();
            var lower = new HashSet<IntPtr>();
            foreach (var hwnd in active)
            {
                if (!WindowPinService.IsOnTop(hwnd) || NeedsPromotion(hwnd, lower, managed))
                    WindowPinService.TrySetTopmost(hwnd, true);
                lower.Add(hwnd);
            }
        }
        finally { _refreshing = false; }
    }

    private static void QueueRefresh()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            // A foreign window can emit hundreds of reorder events in a burst.
            // Coalesce them into one bounded update while retaining a trailing refresh.
            EventTimer.Start();
        }));
    }

    private static void OnWindowEvent(IntPtr hook, uint eventType, IntPtr hwnd, int objectId, int childId, uint thread, uint time)
    {
        if (hwnd != IntPtr.Zero && objectId == 0 && childId == 0) QueueRefresh();
    }

    private static void StartHooks()
    {
        // Out-of-context notifications require no injection, elevation or focus stealing.
        if (_foregroundHook == IntPtr.Zero) _foregroundHook = SetWinEventHook(3, 3, IntPtr.Zero, WinEventCallback, 0, 0, 2);
        if (_reorderHook == IntPtr.Zero) _reorderHook = SetWinEventHook(0x8002, 0x8004, IntPtr.Zero, WinEventCallback, 0, 0, 2);
    }

    private static void StopHooks()
    {
        EventTimer.Stop();
        Interlocked.Exchange(ref _refreshQueued, 0);
        if (_foregroundHook != IntPtr.Zero) { UnhookWinEvent(_foregroundHook); _foregroundHook = IntPtr.Zero; }
        if (_reorderHook != IntPtr.Zero) { UnhookWinEvent(_reorderHook); _reorderHook = IntPtr.Zero; }
    }

    private static bool NeedsPromotion(IntPtr hwnd, HashSet<IntPtr> lowerPriorityWindows, HashSet<IntPtr> managed)
    {
        // Bounded walk prevents pathological external Z-order churn from blocking the dispatcher.
        var above = GetWindow(hwnd, 3);
        for (var remaining = 512; above != IntPtr.Zero && remaining-- > 0; above = GetWindow(above, 3))
        {
            if (!IsWindowVisible(above)) continue;
            if (IsIconic(above) || GetAncestor(above, 3) == hwnd) continue;
            if (lowerPriorityWindows.Contains(above)) return true;
            if (managed.Contains(above)) continue;
            // Ignore transient interaction surfaces, while allowing ordinary tool windows to compete.
            var className = new System.Text.StringBuilder(256);
            GetClassName(above, className, className.Capacity);
            if (KnownWindowCatalog.IsShellWindowClass(className.ToString())) continue;
            GetWindowThreadProcessId(above, out var process);
            if (process == (uint)Environment.ProcessId && (GetWindowLong(above, -20) & 0x08000000) != 0) continue;
            return true;
        }
        return false;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder text, int size);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module,
        WinEventDelegate callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
