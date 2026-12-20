using System.Diagnostics;
using System.IO;
using XCL2.App.Models;

namespace XCL2.App.Services;

public partial class TerracottaService
{
    private sealed record TrackedSession(Session Session, Process? OwnedListener);
    public sealed record SoftwareStopResult(bool Completed, bool HadOwnedTargets, IReadOnlyList<string> Errors);
    private static readonly object LifetimeGate = new();
    private static readonly Dictionary<string, TrackedSession> TrackedSessions = new(StringComparer.Ordinal);
    private static readonly HashSet<Process> ProgramProcesses = new();
    private static readonly Dictionary<string, Task<Session>> PendingLaunches = new(StringComparer.OrdinalIgnoreCase);
    private static bool _stoppingSoftware;
    private static long _stopRevision;
    public static event Action? ActivityChanged;

    public static bool IsStoppingSoftware { get { lock (LifetimeGate) return _stoppingSoftware; } }
    public static bool HasOwnedSoftware
    {
        get
        {
            lock (LifetimeGate)
                return PendingLaunches.Count > 0 || ProgramProcesses.Any(IsRunning) ||
                    TrackedSessions.Values.Any(session => session.OwnedListener is { } process && IsRunning(process));
        }
    }

    private static bool IsRunning(Process process)
    {
        try { return !process.HasExited; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; } // Unknown state must not be reported as a successful stop.
    }

    private static void NotifyActivity()
    {
        foreach (var callback in ActivityChanged?.GetInvocationList() ?? Array.Empty<Delegate>())
            try { ((Action)callback)(); } catch (Exception ex) { LauncherLogService.AppendLine("[陶瓦状态通知] " + ex.Message); }
    }

    private void LaunchTrackedProgram(string? configuredOverridePath)
    {
        if (!LaunchGate.Wait(0))
            throw new InvalidOperationException(Loc.T("Str_Legacy_ab183e53fd5006fb", "正在启动或连接陶瓦服务…"));
        try
        {
            lock (LifetimeGate)
                if (_stoppingSoftware) throw new InvalidOperationException(Loc.T("Str_Multiplayer_StopBusy", "联机软件正在停止，请稍候。"));
            var executable = ResolveExecutable(configuredOverridePath);
            var process = new Process
            {
                StartInfo = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(executable) ?? Environment.CurrentDirectory
                }
            };
            try
            {
                if (!process.Start()) throw new InvalidOperationException("Terracotta did not start a process.");
                TrackStartedProcess(process);
            }
            catch
            {
                lock (LifetimeGate) ProgramProcesses.Remove(process);
                process.Dispose();
                throw;
            }
        }
        finally { LaunchGate.Release(); NotifyActivity(); }
    }

    private static void TrackStartedProcess(Process process)
    {
        _ = process.Handle;
        lock (LifetimeGate) ProgramProcesses.Add(process);
        var retired = 0;
        void OnExit()
        {
            if (Interlocked.Exchange(ref retired, 1) != 0) return;
            NotifyActivity();
            _ = RetireProgramAsync(process);
        }
        process.Exited += (_, _) => OnExit();
        process.EnableRaisingEvents = true;
        if (process.HasExited) OnExit();
        NotifyActivity();
    }

    private static async Task RetireProgramAsync(Process process)
    {
        // Retain the exited GUI/helper's identity until the native handshake has had time to identify its child core.
        await Task.Delay(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        lock (LifetimeGate) ProgramProcesses.Remove(process);
        process.Dispose();
    }

    public async Task<Session> LaunchEmbeddedAsync(string? configuredOverridePath, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var key = configuredOverridePath?.Trim() ?? "";
        Task<Session> launch;
        lock (LifetimeGate)
        {
            if (_stoppingSoftware) throw new InvalidOperationException(Loc.T("Str_Multiplayer_StopBusy", "联机软件正在停止，请稍候。"));
            if (!PendingLaunches.TryGetValue(key, out launch!))
            {
                var revision = _stopRevision;
                launch = Task.Run(() => LaunchEmbeddedTrackedAsync(configuredOverridePath, revision));
                PendingLaunches[key] = launch;
                _ = ObserveLaunchAsync(key, launch);
            }
        }
        NotifyActivity();
        // Cancelling a page only cancels its wait. A started helper still gets a bounded handshake and ownership record.
        return await launch.WaitAsync(token).ConfigureAwait(false);
    }

    private static async Task ObserveLaunchAsync(string key, Task<Session> launch)
    {
        try { await launch.ConfigureAwait(false); }
        catch (Exception ex) { LauncherLogService.AppendLine("[陶瓦启动] " + ex.Message); }
        finally
        {
            lock (LifetimeGate)
                if (PendingLaunches.TryGetValue(key, out var current) && ReferenceEquals(current, launch)) PendingLaunches.Remove(key);
            NotifyActivity();
        }
    }

    private static Session TrackSession(Session session, Process? helper = null)
    {
        Process[] roots;
        TrackedSession? previous;
        lock (LifetimeGate)
        {
            roots = ProgramProcesses.Concat(helper == null ? Array.Empty<Process>() : new[] { helper }).ToArray();
            TrackedSessions.TryGetValue(session.Endpoint.AbsoluteUri, out previous);
        }
        var listener = previous?.OwnedListener;
        if (listener == null || !IsRunning(listener))
            listener = TerracottaProcessOwnership.FindOwnedListener(session.Endpoint, roots);
        // Keep the identity of an owned process even if its API has vanished; it may still need explicit cleanup.
        var tracked = session with { IsOwnedByLauncher = listener != null && TerracottaProcessOwnership.IsCurrentListener(listener, session.Endpoint) };
        lock (LifetimeGate) TrackedSessions[session.Endpoint.AbsoluteUri] = new(tracked, listener);
        if (listener != null && !ReferenceEquals(listener, previous?.OwnedListener))
        {
            var captured = listener;
            listener.Exited += (_, _) => ForgetSession(session.Endpoint, captured);
            try
            {
                listener.EnableRaisingEvents = true;
                if (listener.HasExited) ForgetSession(session.Endpoint, captured);
            }
            catch (InvalidOperationException) { ForgetSession(session.Endpoint, captured); }
        }
        if (previous?.OwnedListener is { } old && !ReferenceEquals(old, listener)) old.Dispose();
        NotifyActivity();
        return tracked;
    }

    private static void ForgetSession(Uri endpoint, Process? expected = null)
    {
        Process? released = null;
        lock (LifetimeGate)
        {
            if (TrackedSessions.TryGetValue(endpoint.AbsoluteUri, out var tracked) &&
                (expected == null || ReferenceEquals(expected, tracked.OwnedListener)))
            {
                released = tracked.OwnedListener;
                TrackedSessions.Remove(endpoint.AbsoluteUri);
                if (CachedSession?.Session.Endpoint == endpoint) CachedSession = null;
            }
        }
        // An in-flight stop can still hold this exact process reference; it handles an already-exited process.
        released?.Dispose();
        NotifyActivity();
    }

    public void ForgetUnavailableSession(Uri endpoint)
    {
        lock (LifetimeGate)
            if (TrackedSessions.TryGetValue(endpoint.AbsoluteUri, out var tracked) && tracked.OwnedListener is { } owned && IsRunning(owned))
                return; // Preserve a live owned core for the explicit Stop button even when its API is unavailable.
        ForgetSession(endpoint);
    }
    public static bool IsKnownSession(Uri endpoint)
    {
        lock (LifetimeGate) return TrackedSessions.ContainsKey(endpoint.AbsoluteUri);
    }

    public async Task<TerracottaServiceStopResult> StopServiceAsync(Uri endpoint, CancellationToken token = default)
    {
        TrackedSession? tracked;
        lock (LifetimeGate) TrackedSessions.TryGetValue(endpoint.AbsoluteUri, out tracked);
        if (tracked?.OwnedListener is not { } listener)
            return new(false, Loc.T("Str_Multiplayer_AttachedServiceHint", "当前陶瓦服务由其他程序启动；本启动器仅连接其房间接口，不会退出该外部服务。"));
        if (!IsRunning(listener)) { ForgetSession(endpoint, listener); return new(true, Loc.T("Str_Multiplayer_ServiceExited", "联机服务已退出。")); }
        if (!TerracottaProcessOwnership.IsCurrentListener(listener, endpoint))
            return new(false, Loc.T("Str_Multiplayer_AttachedServiceHint", "当前陶瓦服务由其他程序启动；本启动器仅连接其房间接口，不会退出该外部服务。"));
        var result = await _api.StopServiceAsync(endpoint, token,
            () => TerracottaProcessOwnership.IsCurrentListener(listener, endpoint)).ConfigureAwait(false);
        if (result.ConfirmedUnavailable && !IsRunning(listener)) ForgetSession(endpoint, listener);
        return result;
    }

    public async Task<SoftwareStopResult> StopOwnedSoftwareAsync()
    {
        lock (LifetimeGate)
        {
            if (_stoppingSoftware) return new(false, true, new[] { Loc.T("Str_Multiplayer_StopBusy", "联机软件正在停止，请稍候。") });
            _stoppingSoftware = true;
            ++_stopRevision;
        }
        NotifyActivity();
        await LaunchGate.WaitAsync().ConfigureAwait(false);
        var errors = new List<string>();
        var hadTargets = false;
        try
        {
            TrackedSession[] sessions;
            Process[] programs;
            lock (LifetimeGate)
            {
                sessions = TrackedSessions.Values.Where(session => session.OwnedListener != null).ToArray();
                programs = ProgramProcesses.Where(IsRunning).ToArray();
            }
            hadTargets = sessions.Length > 0 || programs.Length > 0;
            foreach (var session in sessions)
            {
                string? failure = null;
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
                    var result = await StopServiceAsync(session.Session.Endpoint, timeout.Token).ConfigureAwait(false);
                    if (!result.ConfirmedUnavailable) failure = result.Message;
                }
                catch (Exception ex) { failure = ex.Message; }
                // API unavailability alone does not prove process exit. Finish cleanup of this exact owned core.
                try
                {
                    await StopOwnedProcessAsync(session.OwnedListener!).ConfigureAwait(false);
                    ForgetSession(session.Session.Endpoint, session.OwnedListener);
                }
                catch (Exception ex) { errors.Add(failure == null ? ex.Message : failure + " " + ex.Message); }
            }
            foreach (var process in programs)
            {
                try { await StopOwnedProcessAsync(process).ConfigureAwait(false); }
                catch (Exception ex) { errors.Add(ex.Message); }
            }
            return new(errors.Count == 0, hadTargets, errors);
        }
        finally
        {
            LaunchGate.Release();
            lock (LifetimeGate) _stoppingSoftware = false;
            NotifyActivity();
        }
    }
    private static async Task StopOwnedProcessAsync(Process process)
    {
        if (!IsRunning(process)) return;
        try
        {
            try { process.CloseMainWindow(); }
            catch (System.ComponentModel.Win32Exception) { }
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                if (!IsRunning(process)) return;
                // Only retained processes proven to descend from our own Process.Start reach this branch.
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
        }
        catch (Exception) when (!IsRunning(process)) { }
    }

}
