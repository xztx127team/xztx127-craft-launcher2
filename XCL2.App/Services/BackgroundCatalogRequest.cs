using System.Threading;
using System.Threading.Tasks;

namespace XCL2.App.Services;

/// <summary>Run catalog setup, IO and parsing outside the UI context, with a bounded wait.
/// A provider that ignores cancellation may finish later, but cannot hold the page hostage.</summary>
internal static class BackgroundCatalogRequest
{
    internal static async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> load,
        TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(load);
        cancellationToken.ThrowIfCancellationRequested();
        var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task? cancellation = null;
        var token = request.Token;
        // Include the delegate's synchronous prefix (HTTP/proxy setup and plugin calls).
        // Merely awaiting an async API on the Dispatcher does not move that work off it.
        var work = Task.Run(() => load(token), token);
        try
        {
            return await work.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            cancellation = request.CancelAsync();
            throw;
        }
        finally
        {
            // CancelAsync marks the parent immediately, but its linked callbacks may
            // still be queued. Cancel our token before disposing that link, otherwise
            // an early WaitAsync cancellation could leave the provider running forever.
            if (cancellationToken.IsCancellationRequested) cancellation ??= request.CancelAsync();
            if (cancellation == null) request.Dispose();
            else ObserveFailure(DisposeAfterCancellationAsync(request, cancellation));
            // WaitAsync can finish before an uncooperative provider. Observe late failures;
            // its resources remain owned by the delegate until the actual work ends.
            ObserveFailure(work);
        }
    }

    private static async Task DisposeAfterCancellationAsync(CancellationTokenSource request, Task cancellation)
    {
        // Do not dispose registrations while CancelAsync is still invoking them.
        try { await cancellation.ConfigureAwait(false); }
        finally { request.Dispose(); }
    }

    internal static void Cancel(CancellationTokenSource? request)
    {
        if (request != null) ObserveFailure(request.CancelAsync());
    }

    private static void ObserveFailure(Task task) => _ = task.ContinueWith(
        failed => { _ = failed.Exception; }, CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
        TaskScheduler.Default);
}
