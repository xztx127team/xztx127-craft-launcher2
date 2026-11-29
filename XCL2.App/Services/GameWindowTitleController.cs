namespace XCL2.App.Services;

internal sealed record GameWindowTitleTarget(string SessionId, int Pid, string Version, string Account,
    bool IsExternal, bool IsEmbedded, bool AllowsCustomTitle, Func<bool> IsAlive);

internal interface IGameWindowTitles
{
    IntPtr Find(int pid, IntPtr preferred);
    bool IsGameWindow(IntPtr window, int pid);
    bool TryRead(IntPtr window, int pid, out string title);
    bool TryWrite(IntPtr window, int pid, string title);
}

/// <summary>Single-worker state machine; no native operation is allowed to target an unowned session.</summary>
internal sealed class GameWindowTitleController
{
    private sealed class CaptionState
    {
        internal required IntPtr Window;
        internal required int Pid;
        internal required string Original;
        internal string? Applied;
        internal string? Attempted;
    }
    private readonly IGameWindowTitles _windows;
    private readonly int _launcherPid;
    private readonly Dictionary<string, CaptionState> _states = new(StringComparer.Ordinal);
    internal GameWindowTitleController(IGameWindowTitles windows, int launcherPid)
    { _windows = windows; _launcherPid = launcherPid; }
    internal bool HasTrackedWindows => _states.Count > 0;
    internal void Clear() => _states.Clear();

    internal void Update(IReadOnlyList<GameWindowTitleTarget> targets, string template, IntPtr launcherWindow,
        CancellationToken ct = default)
    {
        template = WindowTitlePolicy.Normalize(template);
        var owned = targets.Where(target => target.AllowsCustomTitle && !target.IsExternal && target.Pid > 0 &&
            (target.IsEmbedded || target.Pid != _launcherPid) && target.IsAlive())
            .DistinctBy(target => target.SessionId).ToArray();
        var live = owned.Select(target => target.SessionId).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in _states.Keys.Where(id => !live.Contains(id)).ToArray()) _states.Remove(stale);

        foreach (var target in owned)
        {
            ct.ThrowIfCancellationRequested();
            if (!target.IsAlive()) { _states.Remove(target.SessionId); continue; }
            _states.TryGetValue(target.SessionId, out var state);
            if (state != null && (state.Pid != target.Pid || state.Window == launcherWindow ||
                                 !_windows.IsGameWindow(state.Window, target.Pid)))
            { _states.Remove(target.SessionId); state = null; }

            var desired = WindowTitlePolicy.FormatGameTitle(template, target.Version, target.Account);
            // Clearing (including a template whose fields are empty) restores conditionally,
            // so a newer caption written by the game wins.
            if (desired.Length == 0)
            {
                if (state == null || Restore(target, state, launcherWindow, ct)) _states.Remove(target.SessionId);
                continue;
            }
            var window = _windows.Find(target.Pid, state?.Window ?? IntPtr.Zero);
            if (window == IntPtr.Zero || window == launcherWindow || !_windows.IsGameWindow(window, target.Pid)) continue;
            if (state != null && state.Window != window)
            {
                // A full-screen transition can replace the render window without ending the process.
                Restore(target, state, launcherWindow, ct);
                _states.Remove(target.SessionId);
                state = null;
            }
            if (!_windows.TryRead(window, target.Pid, out var observed)) continue;
            if (state == null)
            {
                state = new CaptionState { Window = window, Pid = target.Pid, Original = observed };
                _states[target.SessionId] = state;
            }
            else if (state.Applied != observed && state.Attempted != observed) state.Original = observed;
            if (observed == desired) { state.Applied = desired; continue; }
            ct.ThrowIfCancellationRequested();
            if (target.IsAlive() && window != launcherWindow && _windows.IsGameWindow(window, target.Pid))
            {
                // A timed-out WM_SETTEXT may still have reached the game's window procedure.
                // Remember the attempted value, but retain the last confirmed value as well.
                state.Attempted = desired;
                if (_windows.TryWrite(window, target.Pid, desired)) state.Applied = desired;
            }
        }
    }

    private bool Restore(GameWindowTitleTarget target, CaptionState state, IntPtr launcherWindow, CancellationToken ct)
    {
        if (state.Applied == null && state.Attempted == null || !target.IsAlive() || state.Window == launcherWindow ||
            !_windows.IsGameWindow(state.Window, target.Pid)) return true;
        if (!_windows.TryRead(state.Window, target.Pid, out var current)) return false;
        if (current != state.Applied && current != state.Attempted) return true;
        ct.ThrowIfCancellationRequested();
        return target.IsAlive() && _windows.IsGameWindow(state.Window, target.Pid) &&
            _windows.TryWrite(state.Window, target.Pid, state.Original);
    }
}
