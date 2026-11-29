namespace XCL2.App.Services;

/// <summary>Queued actions retain the grant approved when they were requested, even after their UI closes.</summary>
internal sealed class ExperimentalActionAuthorization : IDisposable
{
    private readonly string _featureId;
    private readonly string _authorizationId;
    private readonly CancellationTokenSource _cancellation;
    private readonly CancellationToken _token;
    private readonly Timer _timer;
    private int _revoked;
    private int _disposed;
    internal CancellationToken Token => _token;

    internal ExperimentalActionAuthorization(string featureId, string authorizationId, CancellationToken cancellation)
    {
        _featureId = featureId; _authorizationId = authorizationId;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        _token = _cancellation.Token;
        _timer = new Timer(_ => Verify(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        TokenGateService.Changed += Verify;
        try { ThrowIfRevoked(); _timer.Change(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)); }
        catch { Dispose(); throw; }
    }

    private void Verify()
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _revoked) != 0) return;
        try
        {
            var status = TokenGateService.GetStatus(_featureId);
            if (status.IsUnlocked && status.AuthorizationId == _authorizationId) return;
        }
        catch { /* An unreadable authorization cannot keep a queued action open. */ }
        Interlocked.Exchange(ref _revoked, 1);
        try { _cancellation.Cancel(); }
        catch (ObjectDisposedException) { }
        catch (AggregateException)
        {
            // Cancellation is already signaled. A third-party callback must not crash
            // the timer thread, and exception messages may contain request secrets.
            try { System.Diagnostics.Trace.TraceWarning("实验授权已撤销；部分取消回调执行失败，已停止接受后续阶段。"); }
            catch { }
        }
    }

    internal void ThrowIfRevoked()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Verify();
        if (Volatile.Read(ref _revoked) != 0)
            throw new InvalidOperationException("实验功能授权已到期、已刷新或已重新锁定。已完成的文件会保留，请重新解锁后重新发起操作。");
        Token.ThrowIfCancellationRequested();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        TokenGateService.Changed -= Verify; _timer.Dispose(); _cancellation.Dispose();
    }
}
