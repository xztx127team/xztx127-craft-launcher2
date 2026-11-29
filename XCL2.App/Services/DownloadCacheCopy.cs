using System.IO;

namespace XCL2.App.Services;

/// <summary>A cache hit must obey the same ownership and commit rules as a network download.</summary>
internal static class DownloadCacheCopy
{
    internal static Task CopyAsync(string source, string destination, Action<string> validate,
        CancellationToken cancellationToken) => Task.Run(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        ArchiveImportSafety.CheckLinks(source);
        using var ownership = await DownloadTargetLock.AcquireAsync(destination, cancellationToken).ConfigureAwait(false);
        var temporary = destination + ".cachepart-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (input.Length != output.Length) throw new InvalidDataException("缓存文件复制不完整。");
            }
            cancellationToken.ThrowIfCancellationRequested();
            validate(temporary);
            cancellationToken.ThrowIfCancellationRequested();
            ArchiveImportSafety.CheckLinks(destination);
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }, cancellationToken);
}
