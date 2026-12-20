namespace XCL2.App.Services;

/// <summary>One process-wide budget for actual file GETs. HEAD probes, queued work and hashing do not own slots.</summary>
internal static class DownloadWorkers
{
    private static readonly object Gate = new();
    // 没有等待者时释放连接不分配信号对象。
    private static TaskCompletionSource? changed;
    private static int active;
    internal static int Active => Volatile.Read(ref active);
    internal static int Limit => ConfigService.Active?.Config is { } c
        ? c.EnableMultiThreadDownload ? Math.Clamp(c.MaxDownloadThreads, 1, 64) : 1 : 8;
    internal static void Refresh()
    {
        lock (Gate)
        {
            changed?.TrySetResult();
            changed = null;
        }
    }
    internal static async ValueTask<IDisposable> AcquireAsync(CancellationToken cancellation)
    {
        while (true)
        {
            Task wait;
            lock (Gate)
            {
                cancellation.ThrowIfCancellationRequested();
                if (active < Limit) { active++; return new Lease(); }
                wait = (changed ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
            await wait.WaitAsync(cancellation).ConfigureAwait(false);
        }
    }
    private sealed class Lease : IDisposable
    {
        private int released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            lock (Gate)
            {
                active--;
                if (changed != null && active < Limit) Refresh();
            }
        }
    }
}
