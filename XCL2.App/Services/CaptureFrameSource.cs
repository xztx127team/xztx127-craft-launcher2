using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal sealed class CaptureFrameSource : IDisposable
{
    private const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private readonly CaptureSettings _settings;
    private readonly CaptureWindow? _window;
    private readonly RecordingFrameFit _fit;
    private readonly Rectangle _display;
    private readonly IDirect3DDevice _device;
    private readonly GraphicsCaptureItem _item;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private readonly SemaphoreSlim _frameReady = new(0, 1);
    private readonly RecordingPointerOverlay? _pointer;
    private SizeInt32 _surfaceSize;
    private readonly CaptureFrameBuffers _buffers;
    private readonly int _poolFrames;
    private readonly long _sourceBudget;
    internal int PendingVideoFrames { get; }
    internal string? Adjustment { get; }
    private CapturePixelBuffer? _pixels;
    private CapturePixelBuffer? _rendered;
    private Size _size;
    private volatile bool _closed;
    private int _stopped, _disposed;
    internal Size OutputSize { get; }

    internal static bool IsAvailable() => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && GraphicsCaptureSession.IsSupported();

    internal static bool UseLegacyRecorder(CaptureSettings settings)
    {
        if (WindowsCompatibilityService.Current.IsEnabled || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
            return true;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && !(settings.RecordingCursor ?? settings.IncludeCursor))
            return true;
        try { return !IsAvailable(); }
        catch (Exception ex) when (ex is TypeLoadException or System.Runtime.InteropServices.COMException
            or DllNotFoundException or PlatformNotSupportedException) { return true; }
    }

    internal static bool UseDesktopScreenshot(CaptureSettings settings)
    {
        if (settings.Scope == CaptureScope.Window) return false;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) ||
            (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && !(settings.ScreenshotCursor ?? settings.IncludeCursor)))
            return true;
        var display = DesktopScreenshotFallback.ResolveDisplay(settings.DisplayDevice).Bounds.Size;
        var area = settings.Scope == CaptureScope.Region ? new Size(settings.RegionWidth, settings.RegionHeight) : display;
        var output = settings.OutputWidth > 0 ? new Size(settings.OutputWidth, settings.OutputHeight) : area;
        // GDI reads only the requested rectangle when a full-monitor WGC readback would
        // exceed the budget. A window capture is never substituted with a desktop image.
        long estimate = 16 * CaptureMemoryBudget.MiB + 3 * CaptureMemoryBudget.BgraBytes(display) + 2 * CaptureMemoryBudget.BgraBytes(output);
        return estimate > CaptureMemoryBudget.AvailableBytes(settings.MemoryLimitMb);
    }

    internal CaptureFrameSource(CaptureSettings settings, CaptureWindow? window, bool video)
    {
        if (!IsAvailable())
            throw new NotSupportedException("当前 Windows 图形捕获不可用。请使用 Windows 10 1903 或更新版本，并检查显卡驱动。");
        _settings = settings;
        _fit = video ? settings.RecordingFit : RecordingFrameFit.Fit;
        _window = settings.Scope == CaptureScope.Window ? window ?? throw new ArgumentException("请先选择窗口。") : null;
        nint handle;
        if (_window != null)
        {
            if (!CaptureNative.Matches(_window) || CaptureNative.IsIconic(_window.Handle))
                throw new IOException("目标窗口已关闭或最小化。");
            handle = _window.Handle;
        }
        else
        {
            var display = DesktopScreenshotFallback.ResolveDisplay(settings.DisplayDevice);
            _display = display.Bounds;
            handle = display.Handle;
        }
        _item = CaptureGraphicsInterop.CreateItem(handle, _window != null);
        _surfaceSize = _item.Size;
        CheckFrameSize(_surfaceSize.Width, _surfaceSize.Height);
        var natural = Crop(new Size(_surfaceSize.Width, _surfaceSize.Height)).Size;
        var output = settings.OutputWidth > 0 ? new Size(settings.OutputWidth, settings.OutputHeight) : natural;
        if (video) output = new Size(output.Width & ~1, output.Height & ~1);
        if (output.Width < 1 || output.Height < 1) throw new IOException("目标没有可用画面。");
        CheckFrameSize(output.Width, output.Height);
        long available = CaptureMemoryBudget.AvailableBytes(settings.MemoryLimitMb);
        var sourceSize = new Size(_surfaceSize.Width, _surfaceSize.Height);
        long sourceBytes = CaptureMemoryBudget.BgraBytes(sourceSize);
        long outputBytes = CaptureMemoryBudget.BgraBytes(output);
        // Keep a short pipeline for moving frames. Immutable repeat samples can share their storage.
        int outputFrames = 2;
        if (video)
        {
            var plan = CaptureMemoryBudget.PlanVideo(sourceSize, output, available, settings.OutputWidth == 0);
            PendingVideoFrames = plan.PendingFrames;
            outputFrames = plan.PendingFrames + 2;
            _poolFrames = plan.PoolFrames;
            if (plan.Output != output) Adjustment = $"节省内存 · {plan.Output.Width}×{plan.Output.Height}";
            output = plan.Output;
            outputBytes = CaptureMemoryBudget.BgraBytes(output);
        }
        else
        {
            _poolFrames = 1;
            // WGC texture, software readback and BGRA input, plus render/edit surfaces.
            CaptureMemoryBudget.Require(16 * CaptureMemoryBudget.MiB + 3 * sourceBytes + outputFrames * outputBytes, available);
        }
        OutputSize = output;
        _sourceBudget = (available - 16 * CaptureMemoryBudget.MiB - outputFrames * outputBytes) / (_poolFrames + 2);
        _buffers = new CaptureFrameBuffers(_sourceBudget + outputFrames * outputBytes);
        _device = CaptureGraphicsInterop.CreateDevice();
        try
        {
            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, Format, _poolFrames, _surfaceSize);
            _session = _pool.CreateCaptureSession(_item);
            bool cursor = (video ? settings.RecordingCursor : settings.ScreenshotCursor) ?? settings.IncludeCursor;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) _session.IsCursorCaptureEnabled = cursor;
            else if (!cursor) throw new NotSupportedException("隐藏捕获画面中的指针需要 Windows 10 2004 或更新版本。");
            if (video && (settings.RecordingClickMarks || settings.RecordingTrail != RecordingTrailMode.Off))
                _pointer = new RecordingPointerOverlay(settings);
            _pointer?.Reset();
            _item.Closed += OnClosed;
            _pool.FrameArrived += OnFrameArrived;
            _session.StartCapture();
        }
        catch { Dispose(); throw; }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        // Coalesce notifications; the bounded WGC pool owns the frames until a reader takes one.
        lock (_frameReady)
            if (_frameReady.CurrentCount == 0) _frameReady.Release();
    }

    internal Task<bool> WaitForChangeAsync(TimeSpan timeout, CancellationToken token)
        => _frameReady.WaitAsync(timeout, token);

    private Direct3D11CaptureFrame? TakeLatestFrame()
    {
        _frameReady.Wait(0);
        var latest = _pool.TryGetNextFrame();
        try
        {
            for (int i = 1; latest != null && i < _poolFrames; i++)
            {
                var newer = _pool.TryGetNextFrame();
                if (newer == null) break;
                latest.Dispose();
                latest = newer;
            }
            return latest;
        }
        catch { latest?.Dispose(); throw; }
    }

    private void OnClosed(GraphicsCaptureItem sender, object args) => _closed = true;
    internal void Resume()
    {
        _pointer?.Reset();
        ResetFramePool();
    }

    private void ResetFramePool()
    {
        _pixels?.Dispose();
        _pixels = null;
        _rendered?.Dispose();
        _rendered = null;
        _buffers.Trim();
        _pool.Recreate(_device, Format, _poolFrames, _surfaceSize);
    }

    internal async Task<(CapturePixelBuffer Pixels, bool Changed)> ReadAsync(CancellationToken token)
    {
        var first = Stopwatch.StartNew();
        do
        {
            token.ThrowIfCancellationRequested();
            if (_closed) throw new IOException("捕获目标已关闭。");
            bool changed = false;
            bool recreate = false;
            using (var frame = TakeLatestFrame())
            {
                if (frame != null)
                {
                    var content = frame.ContentSize;
                    if (content.Width < 1 || content.Height < 1) throw new IOException("捕获目标没有可见画面。");
                    if (content.Width != _surfaceSize.Width || content.Height != _surfaceSize.Height)
                    {
                        // After a resize, never sample undefined pixels in the old frame pool.
                        var resizedBytes = CheckFrameSize(content.Width, content.Height);
                        CaptureMemoryBudget.Require(resizedBytes, _sourceBudget);
                        Crop(new Size(content.Width, content.Height)); // A changed display must still contain the full requested region.
                        _surfaceSize = content;
                        recreate = true;
                    }
                    else
                    {
                        using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask(token);
                        var length = CheckFrameSize(bitmap.PixelWidth, bitmap.PixelHeight);
                        _rendered?.Dispose(); _rendered = null;
                        _pixels?.Dispose(); _pixels = null;
                        var pixels = new CapturePixelBuffer(_buffers, length);
                        try { bitmap.CopyToBuffer(pixels.Bytes.AsBuffer(0, length)); }
                        catch { pixels.Dispose(); throw; }
                        _size = new Size(bitmap.PixelWidth, bitmap.PixelHeight);
                        _pixels = pixels; // Published frame buffers are immutable while an encoder sample uses them.
                        changed = true;
                    }
                }
            }
            if (recreate) ResetFramePool();
            if (_pixels != null)
            {
                bool redraw = changed || _pointer != null || _rendered == null;
                if (redraw)
                {
                    var next = Render(_pixels);
                    _rendered?.Dispose();
                    _rendered = next;
                }
                return (_rendered!.Retain(), redraw);
            }
            if (first.Elapsed > TimeSpan.FromSeconds(8))
                throw new IOException("Windows 未返回画面。请还原目标窗口并确认它允许捕获。");
            await WaitForChangeAsync(TimeSpan.FromMilliseconds(200), token);
        } while (true);
    }

    private int CheckFrameSize(int width, int height)
    {
        long bytes = CaptureMemoryBudget.BgraBytes(new Size(width, height));
        CaptureMemoryBudget.Require(bytes, (long)_settings.MemoryLimitMb * CaptureMemoryBudget.MiB);
        return checked((int)bytes);
    }

    private Rectangle Crop(Size source)
    {
        if (_settings.Scope != CaptureScope.Region) return new Rectangle(Point.Empty, source);
        var crop = new Rectangle(_settings.RegionX, _settings.RegionY, _settings.RegionWidth, _settings.RegionHeight);
        if (!new Rectangle(Point.Empty, source).Contains(crop))
            throw new ArgumentException("框选区域已超出所选显示器，请重新框选。");
        return crop;
    }

    private unsafe CapturePixelBuffer Render(CapturePixelBuffer pixels)
    {
        var crop = Crop(_size);
        if (crop.Location == Point.Empty && crop.Size == _size && OutputSize == _size && _pointer == null)
            return pixels.Retain();
        var result = new CapturePixelBuffer(_buffers, checked(OutputSize.Width * OutputSize.Height * 4));
        try
        {
            fixed (byte* input = pixels.Bytes, output = result.Bytes)
            {
                var area = new RectangleF(0, 0, OutputSize.Width, OutputSize.Height);
                // For an unscaled region (including full-size pointer overlays), copy BGRA rows
                // directly and avoid running every pixel through GDI+ interpolation.
                bool unscaled = crop.Size == OutputSize;
                if (unscaled)
                {
                    int rowBytes = crop.Width * 4;
                    if (crop.Width == _size.Width)
                        Buffer.BlockCopy(pixels.Bytes, crop.Y * rowBytes, result.Bytes, 0, result.Length);
                    else
                        for (int row = 0; row < crop.Height; row++)
                            Buffer.BlockCopy(pixels.Bytes, ((crop.Y + row) * _size.Width + crop.X) * 4,
                                result.Bytes, row * rowBytes, rowBytes);
                    if (_pointer == null) return result;
                }
                using var destination = new Bitmap(OutputSize.Width, OutputSize.Height, OutputSize.Width * 4, PixelFormat.Format32bppPArgb, (nint)output);
                using var graphics = Graphics.FromImage(destination);
                if (!unscaled)
                {
                    using var source = new Bitmap(_size.Width, _size.Height, _size.Width * 4, PixelFormat.Format32bppPArgb, (nint)input);
                    if (_fit != RecordingFrameFit.Stretch)
                    {
                        float sx = (float)OutputSize.Width / crop.Width, sy = (float)OutputSize.Height / crop.Height;
                        float scale = _fit == RecordingFrameFit.Crop ? Math.Max(sx, sy) : Math.Min(sx, sy);
                        var width = crop.Width * scale;
                        var height = crop.Height * scale;
                        area = new RectangleF((OutputSize.Width - width) / 2, (OutputSize.Height - height) / 2, width, height);
                    }
                    graphics.Clear(Color.Black);
                    graphics.InterpolationMode = InterpolationMode.Bilinear;
                    graphics.DrawImage(source, area, crop, GraphicsUnit.Pixel);
                }
                if (_pointer != null)
                {
                    var bounds = _window != null ? CaptureGraphicsInterop.WindowBounds(_window.Handle) :
                        new Rectangle(_display.X + crop.X, _display.Y + crop.Y, crop.Width, crop.Height);
                    _pointer.Draw(graphics, bounds, area, _window == null || CaptureNative.GetForegroundWindow() == _window.Handle);
                }
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    internal async Task SaveImageAsync(string path, CancellationToken token)
    {
        var (pixels, _) = await ReadAsync(token);
        using (pixels)
        {
            token.ThrowIfCancellationRequested();
            SaveImage(path, pixels.Bytes, token);
        }
    }

    private unsafe void SaveImage(string path, byte[] pixels, CancellationToken token)
    {
        fixed (byte* address = pixels)
        {
            using var bitmap = new Bitmap(OutputSize.Width, OutputSize.Height, OutputSize.Width * 4, PixelFormat.Format32bppRgb, (nint)address);
            CaptureScreenshotProcessor.Save(_settings, bitmap, path, token);
        }
    }

    internal void StopCapture()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 0) _session?.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _item.Closed -= OnClosed; }
        catch (System.Runtime.InteropServices.COMException ex) { ErrorPresenter.LogFallback("Release capture target", ex); }
        try { StopCapture(); }
        finally
        {
            try
            {
                if (_pool != null) _pool.FrameArrived -= OnFrameArrived;
                _pool?.Dispose();
            }
            finally
            {
                try { _device.Dispose(); }
                finally
                {
                    _buffers.Dispose();
                    _rendered?.Dispose(); _rendered = null;
                    _pixels?.Dispose(); _pixels = null;
                }
            }
        }
    }
}
