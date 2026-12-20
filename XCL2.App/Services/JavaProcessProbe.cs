using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace XCL2.App.Services;

/// <summary>Bounded Java probe. Drain both pipes concurrently and stop a hung executable.</summary>
internal static class JavaProcessProbe
{
    // 只短暂复用成功运行 java -version 得到的版本。手动刷新仍执行实际探测。
    private sealed record ProbeResult(long Size, DateTime Modified, DateTime ReleaseModified, long Checked, string Version);
    private static readonly ConcurrentDictionary<string, ProbeResult> Versions = new(StringComparer.OrdinalIgnoreCase);

    internal static async Task<string?> ReadVersionAsync(string javaPath, CancellationToken ct, TimeSpan? timeout = null,
        bool reuseRecent = false)
    {
        ct.ThrowIfCancellationRequested();
        var probe = JavaEnvironmentPaths.ResolveExecutable(javaPath, preferConsole: true);
        if (probe == null) return null;
        try
        {
            var executable = new FileInfo(probe);
            var cacheable = timeout == null && executable.Exists && (executable.Attributes & FileAttributes.ReparsePoint) == 0;
            var releaseModified = default(DateTime);
            try
            {
                if (cacheable && executable.Directory?.Parent is { } home)
                    releaseModified = File.GetLastWriteTimeUtc(Path.Combine(home.FullName, "release"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { cacheable = false; }
            if (cacheable && reuseRecent && Versions.TryGetValue(probe, out var cached)
                && cached.Size == executable.Length && cached.Modified == executable.LastWriteTimeUtc
                && cached.ReleaseModified == releaseModified && Stopwatch.GetElapsedTime(cached.Checked) < TimeSpan.FromMinutes(2))
                return cached.Version;

            Versions.TryRemove(probe, out _);
            var output = await ReadVersionOutputAsync(probe, timeout ?? TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            var version = JavaVersionOutputPolicy.ParseVersion(output);
            if (JavaVersionOutputPolicy.ParseMajorValue(version) is > 0)
            {
                if (cacheable)
                {
                    if (Versions.Count >= 128) Versions.Clear();
                    Versions[probe] = new(executable.Length, executable.LastWriteTimeUtc, releaseModified, Stopwatch.GetTimestamp(), version!);
                }
                return version;
            }
            // javaw-only distributions may produce no console output, and a cold JVM
            // may hit the deadline. Use the release file only beside an actual PE runtime.
            if (string.IsNullOrWhiteSpace(output) && JavaExecutableArchitecture.TryReadBitness(probe) != null)
                return JavaRuntimeCompatibility.ReadVersionFromRelease(probe);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or InvalidOperationException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            ErrorPresenter.LogFallback($"探测 Java 版本失败：{probe}", ex);
            return null;
        }
    }

    internal static async Task<string?> ReadVersionOutputAsync(string javaExecutable,
        TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(javaExecutable)
        {
            UseShellExecute = false, RedirectStandardError = true,
            RedirectStandardOutput = true, CreateNoWindow = true
        };
        start.ArgumentList.Add("-version");
        using var process = Process.Start(start);
        if (process == null) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var stdout = DrainAsync(process.StandardOutput, deadline.Token);
        var stderr = DrainAsync(process.StandardError, deadline.Token);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            // A child process can retain an inherited pipe even after Java exits.
            await Task.WhenAll(stdout, stderr).WaitAsync(deadline.Token).ConfigureAwait(false);
            var errors = await stderr.ConfigureAwait(false);
            var output = await stdout.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Java -version exited with code {process.ExitCode}.");
            return errors + "\n" + output;
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            // Stream readers observe the same token. Never wait indefinitely while cleaning up.
            try { await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or ObjectDisposedException) { }
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static async Task<string> DrainAsync(StreamReader reader, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        try
        {
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
            {
                // Keep draining after the bound so a verbose shim cannot block on its output pipe.
                var keep = Math.Min(count, Math.Max(0, 64 * 1024 - text.Length));
                if (keep > 0) text.Append(buffer, 0, keep);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        return text.ToString();
    }
}
