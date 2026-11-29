using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Feeds explicitly selected window/display frames and WASAPI samples into the Windows MP4 encoder.</summary>
internal sealed partial class CaptureVideoSession
{
    private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid MoovBeforeMdat = new("f672e3ac-e1e6-4f10-b5ec-5f3b30828816");
    private readonly object _state = new();
    private readonly Stopwatch _clock = new();
    private CaptureAudioMixer? _mixer;
    private bool _started, _paused;
    private int _resetPointer;
    internal string? Adjustment { get; private set; }
    internal bool Started { get { lock (_state) return _started; } }
    internal TimeSpan Duration { get { lock (_state) return _clock.Elapsed; } }

    internal void SetPaused(bool paused)
    {
        lock (_state)
        {
            if (!_started || _paused == paused) return;
            _paused = paused;
            _mixer?.AcceptAudio(!paused);
            if (paused) _clock.Stop();
            else { Interlocked.Exchange(ref _resetPointer, 1); _clock.Start(); }
        }
    }

    internal async Task<string?> RecordAsync(CaptureSettings settings, CaptureWindow? window, string path, CancellationToken stop,
        CaptureArchivePcm? archivePcm)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var frames = new CaptureFrameSource(settings, window, true);
        Adjustment = frames.Adjustment;
        // Check the selected source before opening a microphone or announcing a running session.
        var firstFrame = await frames.ReadAsync(stop);
        firstFrame.Pixels.Dispose();
        bool sound = settings.RecordSystemAudio || (settings.RecordMicrophone && settings.MicrophoneConsent);
        using var mixer = sound ? new CaptureAudioMixer(settings) : null;
        using var videoRequests = new SemaphoreSlim(1);
        using var audioRequests = new SemaphoreSlim(1);
        long step = TimeSpan.TicksPerSecond / settings.FramesPerSecond;
        long videoNext = 0, audioFrames = 0, lastCaptureSlot = -1;
        CapturePixelBuffer? previous = null;
        using var pendingBuffers = new CaptureSampleLedger();
        long sampleId = 0;
        var callbackLock = new object();
        int pendingCallbacks = 0;
        bool closing = false;
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? captureFailure = null;

        uint width = (uint)frames.OutputSize.Width, height = (uint)frames.OutputSize.Height;
        uint channels = settings.MonoAudio ? 1u : 2u;
        int maxPending = frames.PendingVideoFrames;
        var raw = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, width, height);
        raw.Properties[DefaultStride] = width * 4; // Top-down BGRA, without padding between rows.
        raw.FrameRate.Numerator = (uint)settings.FramesPerSecond;
        raw.FrameRate.Denominator = 1;
        var video = new VideoStreamDescriptor(raw);
        var source = sound
            ? new MediaStreamSource(video, new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(CaptureAudioMixer.Rate, channels, 16)))
            : new MediaStreamSource(video);
        source.BufferTime = TimeSpan.Zero;
        source.CanSeek = false;
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 65536, FileOptions.Asynchronous);
        using var destination = file.AsRandomAccessStream();
        var inputsStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stopCapture = end.Token.Register(() =>
        {
            lock (_state) _clock.Stop();
            inputsStopped.TrySetResult();
        });
        var releaseInputs = Task.Run(async () =>
        {
            await inputsStopped.Task;
            try
            {
                try { frames.StopCapture(); }
                finally { mixer?.StopCapture(); }
            }
            finally
            {
                // Stop accepting new video work before releasing driver textures and idle
                // arrays. Buffers already handed to Media Foundation retain their own lease.
                await videoRequests.WaitAsync();
                try
                {
                    frames.Dispose();
                    previous?.Dispose();
                    previous = null;
                }
                finally { videoRequests.Release(); }
            }
        });
        source.Starting += OnStarting;
        source.SampleRequested += OnSampleRequested;
        try
        {
            var profile = settings.VideoCodec == CaptureVideoCodec.H265
                ? MediaEncodingProfile.CreateHevc(VideoEncodingQuality.HD1080p)
                : MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            profile.Audio = sound ? AudioEncodingProperties.CreateAac(CaptureAudioMixer.Rate, channels, (uint)settings.AudioKbps * 1000) : null;
            profile.Video.Width = width;
            profile.Video.Height = height;
            profile.Video.FrameRate.Numerator = (uint)settings.FramesPerSecond;
            profile.Video.FrameRate.Denominator = 1;
            double bpp = .025 + Math.Pow(settings.Quality / 100d, 2) * .26;
            if (settings.VideoCodec == CaptureVideoCodec.H265) bpp *= .7;
            profile.Video.Bitrate = settings.QualityMode
                ? (uint)Math.Clamp(width * (double)height * settings.FramesPerSecond * bpp, 100_000, 200_000_000)
                : (uint)settings.VideoKbps * 1000;
            if (settings.RecordingFastStart) profile.Container.Properties[MoovBeforeMdat] = 1u;
            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = settings.HardwareEncoding };
            var ready = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, destination, profile).AsTask(end.Token);
            if (!ready.CanTranscode && settings.HardwareEncoding && !Started && file.Length == 0)
            {
                transcoder.HardwareAccelerationEnabled = false;
                ready = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, destination, profile).AsTask(end.Token);
            }
            if (!ready.CanTranscode)
                throw new InvalidOperationException($"系统编码器无法使用当前设置（{ready.FailureReason}）。请尝试 H.264、较小分辨率或关闭硬件加速。");
            // Ordinary Stop sends EOS for both streams. The transcoder then finishes the MP4 index.
            using var abort = new CancellationTokenSource();
            using var finalizeTimeout = end.Token.Register(() => abort.CancelAfter(TimeSpan.FromMinutes(3)));
            await ready.TranscodeAsync().AsTask(abort.Token);
            await destination.FlushAsync();
            await file.FlushAsync();
            if (Interlocked.Read(ref sampleId) == 0)
            {
                if (captureFailure != null) throw new IOException(captureFailure.Message, captureFailure);
                stop.ThrowIfCancellationRequested();
                throw new IOException("没有收到可编码的画面。");
            }
            return captureFailure?.Message;
        }
        finally
        {
            source.Starting -= OnStarting;
            source.SampleRequested -= OnSampleRequested;
            lock (callbackLock)
            {
                closing = true;
                if (pendingCallbacks == 0) drained.TrySetResult();
            }
            end.Cancel();
            await drained.Task;
            try { await releaseInputs; }
            catch (Exception ex) { ErrorPresenter.LogFallback("Release screen capture devices", ex); }
            previous?.Dispose();
            lock (_state)
            {
                _clock.Stop();
                _started = false;
                _mixer = null;
            }
        }

        void OnStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
        {
            try
            {
                args.Request.SetActualStartPosition(TimeSpan.Zero);
                lock (_state)
                {
                    if (_started || end.IsCancellationRequested) return;
                    _mixer = mixer;
                    mixer?.AcceptAudio(true);
                    _started = true;
                    _clock.Start();
                }
            }
            catch (Exception ex) when (!end.IsCancellationRequested)
            {
                Interlocked.CompareExchange(ref captureFailure, ex, null);
                end.Cancel();
            }
            catch (Exception) when (end.IsCancellationRequested) { }
        }

        async void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            lock (callbackLock)
            {
                if (closing) return;
                pendingCallbacks++;
            }
            MediaStreamSourceSampleRequestDeferral? deferral = null;
            SemaphoreSlim? gate = null;
            bool taken = false;
            try
            {
                var request = args.Request;
                deferral = request.GetDeferral();
                bool isVideo = request.StreamDescriptor is VideoStreamDescriptor;
                gate = isVideo ? videoRequests : audioRequests;
                await gate.WaitAsync(isVideo ? end.Token : CancellationToken.None);
                taken = true;
                var sample = isVideo ? await NextVideo() : await NextAudio();
                if (sample != null) request.Sample = sample;
            }
            catch (Exception) when (end.IsCancellationRequested)
            {
                // A capture device can finish a pending request while it is closing.
                // Completing this deferral with its default null sample signals EOF.
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref captureFailure, ex, null);
                end.Cancel();
            }
            finally
            {
                try { deferral?.Complete(); }
                catch (Exception ex) { Interlocked.CompareExchange(ref captureFailure, ex, null); end.Cancel(); }
                finally
                {
                    if (taken) gate!.Release();
                    lock (callbackLock)
                    {
                        pendingCallbacks--;
                        if (closing && pendingCallbacks == 0) drained.TrySetResult();
                    }
                }
            }
        }

        async Task<MediaStreamSample> NextVideo()
        {
            while (true)
            {
                await WaitUntilAsync(videoNext, end.Token);
                if (Interlocked.Exchange(ref _resetPointer, 0) != 0) frames.Resume();
                // A slow encoder can ask for further samples before reporting Processed.
                // Maintain timestamps using the last immutable frame instead of filling RAM
                // with a fresh full-resolution buffer for every such request.
                var pending = pendingBuffers.Occupancy;
                bool saturated = pending.Images >= maxPending;
                if (saturated)
                {
                    // Give a busy consumer part of one frame interval to return its buffer.
                    // An encoder that needs another input to make progress can still receive a repeat.
                    await Task.Delay(TimeSpan.FromTicks(Math.Min(step / 3, 12 * TimeSpan.TicksPerMillisecond)), end.Token);
                    pending = pendingBuffers.Occupancy;
                    saturated = pending.Images >= maxPending;
                }
                if (pending.Samples >= maxPending + 16)
                {
                    var stalled = Stopwatch.StartNew();
                    while (pendingBuffers.Occupancy.Samples >= maxPending + 16)
                    {
                        if (stalled.Elapsed >= TimeSpan.FromSeconds(3))
                            throw new IOException("系统编码器持续占用画面，已停止录屏并尝试保存。请降低帧率或分辨率后重试。");
                        await Task.Delay(20, end.Token);
                    }
                    saturated = pendingBuffers.Occupancy.Images >= maxPending;
                }
                long now = Duration.Ticks;
                long slot = now / step;
                // During CFR catch-up, sample current motion once per real frame interval.
                // Requests for additional timestamps in that interval may share the same image.
                bool repeat = previous != null && (saturated || (settings.RecordingFixedFrameRate && lastCaptureSlot == slot));
                var frame = repeat ? (Pixels: previous!.Retain(), Changed: false) : await frames.ReadAsync(end.Token);
                if (!repeat) lastCaptureSlot = slot;
                using var pixels = frame.Pixels;
                if (!saturated && !settings.RecordingFixedFrameRate && previous != null && !frame.Changed && now - videoNext < TimeSpan.TicksPerSecond / 4)
                {
                    long untilHeartbeat = videoNext + TimeSpan.TicksPerSecond / 4 - now;
                    await frames.WaitForChangeAsync(TimeSpan.FromTicks(untilHeartbeat), end.Token);
                    continue;
                }
                end.Token.ThrowIfCancellationRequested();
                long timestamp = previous == null || settings.RecordingFixedFrameRate ? videoNext : Math.Max(slot * step, videoNext);
                var sample = MediaStreamSample.CreateFromBuffer(pixels.Bytes.AsBuffer(0, pixels.Length), TimeSpan.FromTicks(timestamp));
                long id = ++sampleId;
                TrackSample(sample, pendingBuffers, id, pixels);
                sample.Duration = TimeSpan.FromTicks(step);
                previous?.Dispose();
                previous = pixels.Retain();
                videoNext = timestamp + step;
                return sample;
            }
        }

        async Task<MediaStreamSample?> NextAudio()
        {
            const int framesPerBlock = CaptureAudioMixer.Rate / 50;
            long timestamp = audioFrames * TimeSpan.TicksPerSecond / CaptureAudioMixer.Rate;
            int count = framesPerBlock;
            try
            {
                // Leave playback and microphone callbacks one buffer of lookahead.
                await WaitUntilAsync(timestamp + TimeSpan.TicksPerMillisecond * 100, end.Token);
            }
            catch (OperationCanceledException) when (end.IsCancellationRequested)
            {
                // Flush the final lookahead interval from the PCM ring before signalling EOF.
                long remaining = (Duration.Ticks - timestamp) * CaptureAudioMixer.Rate / TimeSpan.TicksPerSecond;
                if (captureFailure != null || remaining <= 0) return null;
                count = (int)Math.Min(framesPerBlock, remaining);
            }
            var bytes = mixer!.ReadPcm(count);
            if (archivePcm != null) await archivePcm.AppendAsync(bytes);
            var sample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), TimeSpan.FromTicks(timestamp));
            sample.Duration = TimeSpan.FromTicks((long)count * TimeSpan.TicksPerSecond / CaptureAudioMixer.Rate);
            audioFrames += count;
            return sample;
        }
    }

    private static void TrackSample(MediaStreamSample sample, CaptureSampleLedger ledger, long id, CapturePixelBuffer pixels)
    {
        ledger.Add(id, pixels);
        try { sample.Processed += (_, _) => ledger.Release(id); }
        catch { ledger.Release(id); throw; }
    }

    private async Task WaitUntilAsync(long ticks, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            long remaining;
            lock (_state)
            {
                remaining = !_started || _paused ? TimeSpan.TicksPerMillisecond * 25 : ticks - _clock.Elapsed.Ticks;
            }
            if (remaining <= 0) return;
            await Task.Delay(TimeSpan.FromTicks(Math.Clamp(remaining, TimeSpan.TicksPerMillisecond, TimeSpan.TicksPerMillisecond * 30)), token);
        }
    }
}
