using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using XCL2.App.Models;

namespace XCL2.App.Services;

public enum CaptureEvent { Started, Stopped, Screenshot }
public sealed record CaptureResult(IReadOnlyList<string> Files, bool Video, CaptureSettings Settings, string? Error);

/// <summary>One capture session per launcher. All public methods/events run on the WPF dispatcher.</summary>
public sealed class ScreenCaptureService
{
    private readonly System.Windows.Threading.Dispatcher _dispatcher;
    private CancellationTokenSource? _cancel;
    private CaptureVideoSession? _recorder;
    private bool _stopRequested;
    private bool _finishingForExit;
    private CancellationTokenSource? _archiveExport;
    public bool IsExportingArchive => _archiveExport != null;
    private Action? _togglePause;
    private string? _recordingEndReason;
    public bool CanPauseRecording => _togglePause != null && !_stopRequested;
    public bool IsRecordingPaused { get; private set; }
    public void ToggleRecordingPause()
    {
        _dispatcher.VerifyAccess();
        if (CanPauseRecording) _togglePause!();
    }

    private Task _session = Task.CompletedTask;
    public bool IsBusy => _cancel != null;
    public string Status { get; private set; } = "就绪";
    public event Action? Changed;
    public event Action<CaptureEvent, CaptureSettings>? Notification;
    public event Action<CaptureResult>? Completed;
    public event Action<string>? Failed;

    public ScreenCaptureService(System.Windows.Threading.Dispatcher dispatcher) => _dispatcher = dispatcher;
    private void SetStatus(string status) { Status = status; Changed?.Invoke(); }

    public Task StartAsync(CaptureSettings settings, bool video, CaptureWindow? window = null, GameProcessInfo? game = null)
    {
        _dispatcher.VerifyAccess();
        if (IsBusy) throw new InvalidOperationException("已有截屏或录屏任务，请先停止或取消。");
        var snapshot = settings.Copy(); snapshot.Validate();
        if (game == null && (snapshot.Scope == CaptureScope.Window || snapshot.WaitForWindowFocus) && window == null)
            throw new ArgumentException("请先选择目标窗口。");
        _finishingForExit = false;
        _cancel = new(); _stopRequested = false; _recordingEndReason = null;
        SetStatus(game == null ? "准备捕获…" : "等待游戏窗口…");
        _session = RunAsync(snapshot, video, window, game, _cancel.Token);
        return _session;
    }

    public void Stop()
    {
        _dispatcher.VerifyAccess();
        if (!IsBusy) return;
        if (_archiveExport != null)
        {
            _archiveExport.Cancel();
            SetStatus("正在取消 MKV 导出，原始 MP4 已保存…");
            return;
        }
        _stopRequested = true;
        _cancel!.Cancel();
        if (_recorder?.Started == true) SetStatus("正在结束录制并保存，请稍候…");
        else SetStatus("正在取消或完成当前文件…");
    }
    // A delayed cancellation from an AI tool must never stop a newer manual capture.
    internal void StopIfCurrent(Task session)
    {
        _dispatcher.VerifyAccess();
        if (ReferenceEquals(_session, session) && !session.IsCompleted) Stop();
    }
    public async Task StopAsync()
    {
        _finishingForExit = true;
        Stop();
        await _session;
    }

    private async Task RunAsync(CaptureSettings s, bool video, CaptureWindow? target, GameProcessInfo? game, CancellationToken token)
    {
        // Always yield so StartAsync stores its task before a synchronous failure/completion.
        await Task.Yield();
        var files = new List<string>(); string? error = null;
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(s.WindowWaitSeconds);
            if (game != null)
            {
                while (game.MainWindowHandle == IntPtr.Zero)
                {
                    token.ThrowIfCancellationRequested();
                    if (game.HasExited) throw new OperationCanceledException("游戏已退出。");
                    if (DateTime.UtcNow >= deadline) throw new TimeoutException("等待游戏窗口超时，未开始录制。");
                    await Task.Delay(200, token);
                }
                var handle = game.MainWindowHandle;
                CaptureNative.GetWindowThreadProcessId(handle, out var pid);
                target = new(handle, pid, game.VersionId);
                s.Scope = CaptureScope.Window; // Automatic capture never falls back to the desktop.
            }
            bool requireFocus = s.WaitForWindowFocus || (video && s.Scope == CaptureScope.Window && s.RecordingStopOnFocusLoss);
            if (requireFocus)
            {
                SetStatus("请切换到选定窗口，切换成功后开始倒计时…");
                while (CaptureNative.GetForegroundWindow() != target!.Handle || CaptureNative.IsIconic(target.Handle))
                {
                    CheckTarget(target);
                    if (DateTime.UtcNow >= deadline) throw new TimeoutException("等待窗口切换超时，未开始捕获。");
                    await Task.Delay(100, token);
                }
            }
            for (int remaining = s.DelaySeconds; remaining > 0; remaining--)
            {
                SetStatus($"{remaining} 秒后开始{(video ? "录屏" : "截屏")}…");
                await Task.Delay(1000, token);
            }
            int count = video ? 1 : s.ScreenshotCount;
            var sessionTime = DateTime.Now;
            string sessionId = Guid.NewGuid().ToString("N");
            string directory = s.SaveDirectory;
            if (s.GroupByCaptureType) directory = Path.Combine(directory, video ? "Recordings" : "Screenshots");
            if (s.GroupByDate) directory = Path.Combine(directory, sessionTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            if (count > 1 && s.SeparateBurstFolder)
                directory = Path.Combine(directory, $"Burst-{sessionTime:HHmmss}-{sessionId}");
            await Task.Run(() => Directory.CreateDirectory(directory), token);
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (target != null && (s.Scope == CaptureScope.Window || s.WaitForWindowFocus)) CheckTarget(target);
                if (requireFocus && CaptureNative.GetForegroundWindow() != target!.Handle)
                    throw new InvalidOperationException("倒计时或连拍期间目标窗口已失去焦点，捕获已取消。");
                bool legacyVideo = video && CaptureFrameSource.UseLegacyRecorder(s);
                string extension = video ? (legacyVideo ? ".avi" : ".mp4") : s.ImageFormat switch
                { CaptureImageFormat.Jpeg => ".jpg", CaptureImageFormat.Bmp => ".bmp", CaptureImageFormat.Tiff => ".tiff", _ => ".png" };
                string stem = $"{s.FileNamePrefix}-{sessionTime:yyyyMMdd-HHmmss-fff}-{sessionId}";
                if (count > 1) stem += $"-{i + 1:D4}";
                string output = Path.Combine(directory, stem + extension);
                string partial = Path.Combine(directory, stem + ".partial" + extension);
                bool wantsArchive = video && !legacyVideo && s.AudioFormat != CaptureAudioFormat.Aac && (s.RecordSystemAudio || s.RecordMicrophone);
                // Keep a few seconds of output space available for the MP4 index even if PCM uses the rest of this disk.
                int finalizeReserve = Math.Max(8, s.VideoKbps / 2000);
                using var archivePcm = wantsArchive ? new CaptureArchivePcm(directory,
                    () => HasDiskReserve(directory, s.RecordingDiskReserveMiB + finalizeReserve)) : null;
                try
                {
                    var stopReason = await RecordOneAsync(s, video, target, game, partial, token, legacyVideo, archivePcm);
                    if (stopReason != null) error = stopReason;
                    if (!File.Exists(partial) || new FileInfo(partial).Length == 0) throw new IOException("捕获未产生有效文件。");
                    File.Move(partial, output); // Publish success only after native completion and file finalization.
                    files.Add(output);
                    if (archivePcm != null)
                    {
                        var exportMessage = await ExportArchiveAsync(s, output, files, archivePcm);
                        if (exportMessage != null)
                            error = error == null ? exportMessage : error + "\n" + exportMessage;
                    }
                    Notification?.Invoke(video ? CaptureEvent.Stopped : CaptureEvent.Screenshot, s);
                }
                catch
                {
                    // A failed native write is not advertised as successful. Retain nonempty partials for recovery.
                    if (!video && s.NeedsScreenshotProcessing && File.Exists(partial)) File.Delete(partial);
                    else if (File.Exists(partial) && new FileInfo(partial).Length > 0)
                        error = "未完成文件保留在：" + partial;
                    else if (File.Exists(partial)) File.Delete(partial);
                    throw;
                }
                if (i + 1 < count)
                {
                    SetStatus($"已截屏 {i + 1}/{count}，等待 {s.ScreenshotIntervalSeconds} 秒…");
                    await Task.Delay(TimeSpan.FromSeconds(s.ScreenshotIntervalSeconds), token);
                }
            }
        }
        catch (OperationCanceledException) { SetStatus("任务已停止"); }
        catch (Exception ex) { error = ex.Message + (error == null ? "" : "\n" + error); }
        finally
        {
            _recorder = null;
            _cancel?.Dispose(); _cancel = null;
            SetStatus(error == null ? (files.Count > 0 ? $"{_recordingEndReason}已保存 {files.Count} 个文件" : "已取消") : "捕获失败 / 部分完成");
        }
        if (files.Count > 0) Completed?.Invoke(new(files, video, s, error));
        else if (error != null) Failed?.Invoke(error);
    }

    private async Task<string?> ExportArchiveAsync(CaptureSettings settings, string mp4, List<string> files, CaptureArchivePcm archivePcm)
    {
        // The MP4 has already been finalized. Stopping the recorder triggers this export,
        // while cancelling the export (or exiting the launcher) keeps that playable file.
        if (_finishingForExit)
        {
            _recordingEndReason = "已保存原始 MP4。";
            return null;
        }
        using var export = new CancellationTokenSource();
        _archiveExport = export;
        string archive = Path.ChangeExtension(mp4, ".mkv");
        string codec = settings.AudioFormat == CaptureAudioFormat.Opus ? "opus" : "flac";
        SetStatus($"正在导出 MKV · {settings.AudioFormat}，取消后保留原始 MP4…");
        try
        {
            await Task.Run(() => CaptureMatroskaExport.Write(mp4, archive, codec, export.Token,
                settings.AudioKbps, archivePcm.Rewind(), settings.MonoAudio ? 1 : 2), export.Token);
            files[^1] = archive;
            try { File.Delete(mp4); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                files.Add(mp4);
                return "MKV 已保存，另保留原始文件：" + mp4;
            }
            return null;
        }
        catch (OperationCanceledException) when (export.IsCancellationRequested)
        {
            _recordingEndReason = "已取消 MKV 导出，原始 MP4 已保留。";
            return null;
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback("Export recording audio to Matroska", ex);
            return $"MKV 导出失败，原始 MP4 已保留。{ex.Message}";
        }
        finally { _archiveExport = null; }
    }

    private static void CheckTarget(CaptureWindow target)
    {
        if (!CaptureNative.Matches(target)) throw new InvalidOperationException("目标窗口已关闭或被替换，未捕获其他窗口。");
        if (CaptureNative.IsIconic(target.Handle)) throw new InvalidOperationException("目标窗口已最小化，请还原窗口后重试。");
    }

    private async Task<string?> RecordOneAsync(CaptureSettings s, bool video, CaptureWindow? target, GameProcessInfo? game,
        string path, CancellationToken token, bool legacyVideo, CaptureArchivePcm? archivePcm = null)
    {
        token.ThrowIfCancellationRequested();
        using var process = Process.GetCurrentProcess();
        long memoryLimit = (long)s.MemoryLimitMb * 1048576;
        if (process.WorkingSet64 > memoryLimit) throw new IOException("启动器内存已超过停止阈值，请提高阈值或减少占用。");
        if (!video)
        {
            SetStatus("正在截屏…");
            await Task.Run(async () =>
            {
                if (game == null && CaptureFrameSource.UseDesktopScreenshot(s))
                {
                    DesktopScreenshotFallback.Save(s, path, token);
                    return;
                }
                using var capture = new CaptureFrameSource(s, target, false);
                await capture.SaveImageAsync(path, token);
            }, token);
            return null;
        }

        string directory = Path.GetDirectoryName(path)!;
        bool reserveDisk = s.RecordingDiskReserveMiB > 0;
        if (reserveDisk && !await Task.Run(() => HasDiskReserve(directory, s.RecordingDiskReserveMiB), token))
            throw new IOException("可用磁盘空间低于预留值，未开始录制。");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var recorder = new CaptureVideoSession();
        _recorder = recorder;
        SetStatus("正在初始化 Windows 录屏引擎…");
        var worker = Task.Run(() => legacyVideo
            ? recorder.RecordLegacyAsync(s, target, path, stop.Token)
            : recorder.RecordAsync(s, target, path, stop.Token, archivePcm), stop.Token);
        var elapsed = Stopwatch.StartNew();
        Task<(long Bytes, bool Space, string? Error)>? diskProbe = null;
        long bytes = 0, nextProbe = 0;
        string? warning = null;
        long nextStatus = 0;
        bool announced = false;
        void Finish(string reason)
        {
            _recordingEndReason = reason;
            _togglePause = null;
            stop.Cancel();
            SetStatus(reason + "正在保存…");
        }
        try
        {
            while (!worker.IsCompleted)
            {
                await Task.WhenAny(worker, Task.Delay(150));
                if (worker.IsCompleted || stop.IsCancellationRequested) continue;
                if (recorder.Started && !announced)
                {
                    announced = true;
                    _togglePause = () =>
                    {
                        IsRecordingPaused = !IsRecordingPaused;
                        recorder.SetPaused(IsRecordingPaused);
                        SetStatus(IsRecordingPaused ? "录屏已暂停" : "正在录屏");
                    };
                    SetStatus(recorder.Adjustment == null ? "正在录屏" : "正在录屏 · " + recorder.Adjustment);
                    Notification?.Invoke(CaptureEvent.Started, s);
                }
                process.Refresh();
                // FileInfo and free-space queries can block on a removable or network drive.
                // Keep one probe in flight while the dispatcher continues to handle Stop/Pause.
                if (diskProbe?.IsCompleted == true)
                {
                    var result = await diskProbe;
                    diskProbe = null;
                    bytes = result.Bytes;
                    if (!result.Space || result.Error != null)
                    {
                        warning = result.Error;
                        Finish(warning ?? "已达到磁盘预留空间，");
                        continue;
                    }
                }
                if (diskProbe == null && elapsed.ElapsedMilliseconds >= nextProbe)
                {
                    nextProbe = elapsed.ElapsedMilliseconds + 400;
                    diskProbe = Task.Run(() =>
                    {
                        try
                        {
                            var info = new FileInfo(path);
                            return (info.Exists ? info.Length : 0L, !reserveDisk || HasDiskReserve(directory, s.RecordingDiskReserveMiB), (string?)null);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        { return (0L, false, "无法检查保存磁盘，已停止录制：" + ex.Message); }
                    });
                }
                var duration = recorder.Duration;
                if (process.WorkingSet64 > memoryLimit) Finish("已达到内存停止阈值，");
                else if (game?.HasExited == true) Finish("游戏已退出，");
                else if (s.Scope == CaptureScope.Window && target != null && (!CaptureNative.Matches(target) || CaptureNative.IsIconic(target.Handle)))
                    Finish("目标窗口已关闭或最小化，");
                else if (s.Scope == CaptureScope.Window && target != null && s.RecordingStopOnFocusLoss && CaptureNative.GetForegroundWindow() != target.Handle)
                    Finish("目标窗口已离开前台，");
                else if (!announced && elapsed.Elapsed > TimeSpan.FromSeconds(30))
                {
                    warning = "初始化录屏超时，请检查显卡驱动和 Windows 媒体功能。";
                    Finish(warning);
                }
                else if (s.RecordingDurationSeconds > 0 && duration.TotalSeconds >= s.RecordingDurationSeconds) Finish("已达到录制时长，");
                else if (s.RecordingSizeLimitMiB > 0 && bytes >= (long)s.RecordingSizeLimitMiB * 1048576) Finish("已达到文件大小阈值，");
                else if (announced && elapsed.ElapsedMilliseconds >= nextStatus)
                {
                    nextStatus = elapsed.ElapsedMilliseconds + 1000;
                    if (CaptureMemoryBudget.SystemUnderPressure())
                    {
                        Finish("系统可用内存不足，");
                        continue;
                    }
                    SetStatus($"{(IsRecordingPaused ? "已暂停" : "正在录屏")} · {duration:hh\\:mm\\:ss} · {bytes / 1048576.0:F1} MiB" + (recorder.Adjustment == null ? "" : " · " + recorder.Adjustment));
                }
            }
            try { return (await worker) ?? warning; }
            catch (OperationCanceledException) when (warning != null) { throw new IOException(warning); }
        }
        finally
        {
            stop.Cancel();
            try { await worker; } catch { /* The original exception is reported by RunAsync. */ }
            _recorder = null;
            _togglePause = null;
            IsRecordingPaused = false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong available, out ulong total, out ulong free);
    private static bool HasDiskReserve(string directory, int reserveMiB)
    {
        string drivePath = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        if (!GetDiskFreeSpaceEx(drivePath, out var available, out _, out _))
            throw new IOException("无法读取保存目录的剩余磁盘空间。", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
        return available >= (ulong)reserveMiB * 1048576;
    }

}
