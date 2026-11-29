using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace XCL2.App.Services;

internal static partial class DownloadedLanguagePacks
{
    internal const string MirrorUrl = "http://lang.xcl2.xztx127.dpdns.org/xcllang.zip";

    // Only used after an explicit selection. The scheduled check still uses the official manifest.
    internal static Task InstallFromMirrorAsync(IReadOnlyList<string> codes, CancellationToken cancellation,
        IProgress<(string Code, bool Ready)>? progress = null) => Task.Run(async () =>
    {
        var missing = new List<string>();
        foreach (string code in codes.Distinct(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            if (HasUsablePack(code)) progress?.Report((code, true));
            else missing.Add(code);
        }
        if (missing.Count == 0) return;
        progress?.Report((missing[0], false));
        string path = Path.Combine(Path.GetTempPath(), $"xcl2-lang-{Guid.NewGuid():N}.zip");
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await DownloadMirrorBundleAsync(file, cancellation).ConfigureAwait(false);
        await file.FlushAsync(cancellation).ConfigureAwait(false);
        try
        {
            using var zip = AiBoundedArchive.Open(file, 256, cancellation);
            await ImportBundleAsync(zip, missing, cancellation, progress, keepInstalled: true).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or EndOfStreamException)
        {
            throw new InvalidDataException("Invalid language bundle data.", ex);
        }
    }, cancellation);

    private static bool HasUsablePack(string code)
    {
        try { _ = ReadLocal(code); return true; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException
            or InvalidDataException or EndOfStreamException or JsonException) { return false; }
    }

    private static async Task DownloadMirrorBundleAsync(FileStream file, CancellationToken cancellation)
    {
        var address = new Uri(MirrorUrl);
        var idle = TimeSpan.FromSeconds(35);
        using var transfer = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token = transfer.Token;
        try
        {
            for (int redirects = 0; ; redirects++)
            {
                transfer.CancelAfter(idle);
                using var response = await Http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    var location = response.Headers.Location;
                    if (redirects >= 4 || location == null || !Uri.TryCreate(address, location, out var next)
                        || !string.Equals(address.IdnHost, next.IdnHost, StringComparison.OrdinalIgnoreCase)
                        || next.UserInfo.Length != 0 || !next.IsDefaultPort
                        || !(next.Scheme == Uri.UriSchemeHttps || next.Scheme == Uri.UriSchemeHttp && address.Scheme == Uri.UriSchemeHttp))
                        throw new HttpRequestException("Unsupported language mirror redirect.");
                    address = next;
                    continue;
                }
                response.EnsureSuccessStatusCode();
                long? expected = response.Content.Headers.ContentLength;
                if (expected is <= 0 or > MaxBundle) throw new InvalidDataException("Invalid language bundle size.");
                await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                var buffer = new byte[65536];
                while (true)
                {
                    transfer.CancelAfter(idle);
                    int read;
                    try { read = await input.ReadAsync(buffer, token).ConfigureAwait(false); }
                    catch (IOException ex) { throw new HttpRequestException("Language mirror transfer interrupted.", ex); }
                    if (read == 0) break;
                    if (file.Position + read > MaxBundle) throw new InvalidDataException("Language bundle is too large.");
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                }
                if (file.Position == 0 || expected.HasValue && file.Position != expected.Value)
                    throw new InvalidDataException("Incomplete language bundle.");
                return;
            }
        }
        catch (OperationCanceledException ex) when (!cancellation.IsCancellationRequested)
        {
            throw new HttpRequestException("Language mirror timed out.", ex);
        }
    }
}
