namespace XCL2.App.Services;

// Exact-sized arrays avoid power-of-two rounding of multi-megabyte frames. A session
// holds at most two idle arrays and drops its cache on a source resize or shutdown.
internal sealed class CaptureFrameBuffers(long limit) : IDisposable
{
    private readonly List<byte[]> _idle = new(2);
    private long _leased, _idleBytes;
    private bool _closed;

    internal byte[] Rent(int length)
    {
        lock (_idle)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            CaptureMemoryBudget.Require(checked(_leased + length), limit);
            int hit = _idle.FindIndex(buffer => buffer.Length == length);
            _leased += length;
            if (hit >= 0)
            {
                var buffer = _idle[hit];
                _idle.RemoveAt(hit);
                _idleBytes -= buffer.Length;
                return buffer;
            }
            if (_leased + _idleBytes > limit)
            {
                _idle.Clear();
                _idleBytes = 0;
            }
        }
        try { return GC.AllocateUninitializedArray<byte>(length); }
        catch { lock (_idle) _leased -= length; throw; }
    }

    internal void Return(byte[] buffer)
    {
        lock (_idle)
        {
            _leased -= buffer.Length;
            if (!_closed && _idle.Count < 2 && _leased + buffer.Length + _idleBytes <= limit)
            {
                _idle.Add(buffer);
                _idleBytes += buffer.Length;
            }
        }
    }

    internal void Trim() { lock (_idle) { _idle.Clear(); _idleBytes = 0; } }
    public void Dispose() { lock (_idle) { _closed = true; _idle.Clear(); _idleBytes = 0; } }
}

internal sealed class CapturePixelBuffer(CaptureFrameBuffers pool, int length) : IDisposable
{
    private int _holders = 1;
    private byte[]? _bytes = pool.Rent(length);
    internal byte[] Bytes => _bytes ?? throw new ObjectDisposedException(nameof(CapturePixelBuffer));
    internal int Length { get; } = length;
    internal CapturePixelBuffer Retain() { Interlocked.Increment(ref _holders); return this; }
    public void Dispose()
    {
        if (Interlocked.Decrement(ref _holders) != 0) return;
        var array = Interlocked.Exchange(ref _bytes, null);
        if (array != null) pool.Return(array);
    }
}

// An encoder can keep several timestamps for the same image. Account for distinct
// pixel payloads separately so an encoder with lookahead continues receiving new images.
internal sealed class CaptureSampleLedger : IDisposable
{
    private readonly Dictionary<long, CapturePixelBuffer> _samples = new();
    private readonly Dictionary<CapturePixelBuffer, int> _uses = new();

    internal (int Samples, int Images) Occupancy
    {
        get { lock (_samples) return (_samples.Count, _uses.Count); }
    }

    internal void Add(long id, CapturePixelBuffer pixels)
    {
        lock (_samples)
        {
            _samples.Add(id, pixels.Retain());
            _uses.TryGetValue(pixels, out var count);
            _uses[pixels] = count + 1;
        }
    }

    internal void Release(long id)
    {
        lock (_samples)
        {
            if (!_samples.Remove(id, out var buffer)) return;
            if (_uses[buffer] == 1) _uses.Remove(buffer);
            else _uses[buffer]--;
            buffer.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_samples)
        {
            foreach (var buffer in _samples.Values) buffer.Dispose();
            _samples.Clear();
            _uses.Clear();
        }
    }
}
