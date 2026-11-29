using System.Diagnostics;
using System.IO;

namespace XCL2.App.Services;

/// <summary>Temporary, session-owned mixed PCM for lossless or Opus export. The playable MP4 is independent.</summary>
internal sealed class CaptureArchivePcm : IDisposable
{
    private readonly Func<bool> _canAppend;
    private FileStream? _file;
    private string? _error;
    private long _nextSpaceCheck;

    internal CaptureArchivePcm(string directory, Func<bool> canAppend)
    {
        _canAppend = canAppend;
        try
        {
            var path = Path.Combine(directory, ".xcl2-audio-" + Guid.NewGuid().ToString("N") + ".tmp");
            _file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Disable(ex); }
    }

    // Called by the encoder's serialized audio lane, which also supplies the AAC fallback track.
    internal async ValueTask AppendAsync(byte[] pcm)
    {
        if (_file == null) return;
        try
        {
            long now = Stopwatch.GetTimestamp();
            if (now >= _nextSpaceCheck)
            {
                _nextSpaceCheck = now + Stopwatch.Frequency;
                if (!_canAppend()) throw new IOException("保存目录剩余空间不足以同时存放原始音轨和 MP4。");
            }
            await _file.WriteAsync(pcm.AsMemory());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Disable(ex); }
    }

    // Called after all recording deferrals have completed. The caller borrows this stream during export.
    internal Stream Rewind()
    {
        if (_file == null) throw new IOException(_error ?? "原始混音临时文件不可用。");
        _file.Flush();
        if (_file.Length == 0) throw new IOException("没有录制到可导出的音频样本。");
        _file.Position = 0;
        return _file;
    }

    private void Disable(Exception ex)
    {
        _error = ex.Message;
        ErrorPresenter.LogFallback("Store original recording audio", ex);
        Dispose();
    }

    public void Dispose()
    {
        var file = _file;
        _file = null;
        try { file?.Dispose(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ErrorPresenter.LogFallback("Close original recording audio", ex); }
    }
}
