using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal sealed partial class CaptureVideoSession
{
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out WindowRect rect);
    [StructLayout(LayoutKind.Sequential)] private struct WindowRect { public int Left, Top, Right, Bottom; }

    internal async Task<string?> RecordLegacyAsync(CaptureSettings s, CaptureWindow? target, string path, CancellationToken stop)
    {
        var window = s.Scope == CaptureScope.Window ? target ?? throw new IOException("请先选择窗口。") : null;
        Rectangle Bounds()
        {
            using var dpi = new DesktopScreenshotFallback.PhysicalPixelScope();
            if (window != null)
            {
                if (!CaptureNative.Matches(window) || CaptureNative.IsIconic(window.Handle) ||
                    !GetWindowRect(window.Handle, out var rect)) throw new IOException("录制窗口已关闭或最小化。");
                return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            }
            var monitor = DesktopScreenshotFallback.ResolveDisplay(s.DisplayDevice).Bounds;
            if (s.Scope != CaptureScope.Region) return monitor;
            var region = new Rectangle(s.RegionX, s.RegionY, s.RegionWidth, s.RegionHeight);
            region.Offset(monitor.Location);
            if (!monitor.Contains(region)) throw new IOException("录制选区已超出显示器。");
            return region;
        }

        var area = Bounds();
        var output = s.OutputWidth > 0 ? new Size(s.OutputWidth, s.OutputHeight) : area.Size;
        CaptureMemoryBudget.Require(16 * CaptureMemoryBudget.MiB + CaptureMemoryBudget.BgraBytes(area.Size) +
            3 * CaptureMemoryBudget.BgraBytes(output), CaptureMemoryBudget.AvailableBytes(s.MemoryLimitMb));
        using var frame = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
        using var scaled = new Bitmap(output.Width, output.Height, PixelFormat.Format24bppRgb);
        using var source = Graphics.FromImage(frame);
        using var screen = Graphics.FromImage(scaled);
        screen.InterpolationMode = InterpolationMode.Bilinear;
        using var jpeg = new MemoryStream();
        var encoder = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
        using var compression = new EncoderParameters(1);
        compression.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Clamp(s.Quality, 1, 100));
        bool cursor = s.RecordingCursor ?? s.IncludeCursor;
        var overlay = new RecordingPointerOverlay(s);
        bool sound = s.RecordSystemAudio || (s.RecordMicrophone && s.MicrophoneConsent);
        using var mixer = sound ? new CaptureAudioMixer(s) : null;
        stop.ThrowIfCancellationRequested();
        using var avi = new LegacyAviWriter(path, output, s.FramesPerSecond, sound ? (s.MonoAudio ? 1 : 2) : 0);
        var sx = (float)output.Width / area.Width;
        var sy = (float)output.Height / area.Height;
        var scale = s.RecordingFit == RecordingFrameFit.Crop ? Math.Max(sx, sy) : Math.Min(sx, sy);
        var draw = s.RecordingFit == RecordingFrameFit.Stretch ? new RectangleF(0, 0, output.Width, output.Height) :
            new RectangleF((output.Width - area.Width * scale) / 2, (output.Height - area.Height * scale) / 2,
                area.Width * scale, area.Height * scale);
        long writtenAudio = 0;
        int frames = 0;
        Adjustment = "兼容录屏 · AVI / MJPEG";
        overlay.Reset();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                bool paused;
                lock (_state) paused = _paused;
                if (paused || frames > 0 && Duration.TotalSeconds * s.FramesPerSecond < frames)
                {
                    await Task.Delay(8).ConfigureAwait(false);
                    continue;
                }
                var next = Bounds();
                if (next.Size != area.Size) return "捕获目标尺寸已改变，录屏已保存。";
                area = next;
                using (var dpi = new DesktopScreenshotFallback.PhysicalPixelScope())
                {
                    if (window == null) DesktopScreenshotFallback.CopyScreen(source, area, cursor);
                    else
                    {
                        var dc = source.GetHdc();
                        try
                        {
                            if (!PrintWindow(window.Handle, dc, OperatingSystem.IsWindowsVersionAtLeast(6, 3) ? 2u : 0u))
                                throw new IOException("目标窗口无法提供兼容录屏画面。");
                            if (cursor && CaptureNative.GetForegroundWindow() == window.Handle)
                                DesktopScreenshotFallback.DrawPointer(dc, area.Location);
                        }
                        finally { source.ReleaseHdc(dc); }
                    }
                }
                screen.Clear(Color.Black);
                screen.DrawImage(frame, draw);
                if (Interlocked.Exchange(ref _resetPointer, 0) != 0) overlay.Reset();
                overlay.Draw(screen, area, draw, window == null || CaptureNative.GetForegroundWindow() == window.Handle);
                jpeg.SetLength(0);
                scaled.Save(jpeg, encoder, compression);
                if (frames == 0)
                {
                    lock (_state) { _mixer = mixer; mixer?.AcceptAudio(true); _started = true; _clock.Start(); }
                }
                int due = Math.Max(frames + 1, (int)(Duration.TotalSeconds * s.FramesPerSecond) + 1);
                do
                {
                    avi.Video(jpeg.GetBuffer(), checked((int)jpeg.Length));
                    frames++;
                    if (mixer != null)
                    {
                        var end = (long)frames * CaptureAudioMixer.Rate / s.FramesPerSecond;
                        avi.Audio(mixer.ReadPcm((int)(end - writtenAudio)));
                        writtenAudio = end;
                    }
                    if (avi.NearLimit) return "已达到兼容 AVI 的单文件大小上限。";
                } while (frames < due && !stop.IsCancellationRequested);
            }
            if (frames == 0) stop.ThrowIfCancellationRequested();
            return null;
        }
        finally { lock (_state) { _clock.Stop(); _started = false; _mixer = null; } }
    }
}
