using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Watch a visible gate only; actions still verify authorization at execution time.</summary>
internal sealed class ExperimentalAccessWatcher : IDisposable
{
    private readonly OverlayDialogControl _owner;
    private readonly string _featureId;
    private readonly Action<ExperimentalAccessStatus> _update;
    private readonly Action<Exception> _failure;
    private readonly DispatcherTimer _timer;
    private bool _disposed;
    private bool _refreshing;

    internal ExperimentalAccessWatcher(OverlayDialogControl owner, string featureId,
        Action<ExperimentalAccessStatus> update, Action<Exception> failure)
    {
        _owner = owner; _featureId = featureId; _update = update; _failure = failure;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Refresh(), owner.Dispatcher);
        TokenGateService.Changed += Changed;
        owner.OverlayClosed += (_, _) => Dispose();
        _timer.Start();
        Refresh();
    }

    internal void Refresh()
    {
        if (_disposed || _refreshing) return;
        _refreshing = true;
        try { _update(TokenGateService.GetStatus(_featureId)); }
        catch (Exception ex) { _failure(ex); }
        finally { _refreshing = false; }
    }

    private void Changed()
    {
        if (_disposed || _owner.Dispatcher.HasShutdownStarted) return;
        if (_owner.Dispatcher.CheckAccess()) Refresh();
        else _owner.Dispatcher.BeginInvoke(new Action(Refresh));
    }

    internal static string Describe(ExperimentalAccessStatus state)
    {
        if (state.IsDebug) return "--debug 会话：已开放；仍可查看普通模式的密钥管理。";
        if (state.IsPermanent) return "作者签发的永久密钥已验证，本功能持续解锁。";
        var remaining = state.ExpiresAt - DateTimeOffset.UtcNow;
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        var prefix = state.IsUnlocked ? "本周期已解锁" : "本周期尚未解锁";
        return $"{prefix} · 距临时密钥刷新 {Math.Floor(remaining.TotalHours):00}:{remaining.Minutes:00}:{remaining.Seconds:00}\n" +
            $"本周期截止：{state.ExpiresAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}；解锁或查看密码不会延长截止时间。";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _timer.Stop(); TokenGateService.Changed -= Changed;
    }
}
