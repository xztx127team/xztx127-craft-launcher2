using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using XCL2.App.Models;
using XCL2.App.Views;

namespace XCL2.App.Services;

/// <summary>Launcher lifetime integration: game tracking, shortcuts, notifications and embedded results.</summary>
public sealed class CaptureCoordinator : IDisposable
{
    private readonly MainWindow _owner;
    private readonly HashSet<string> _seenGames = new();
    private const int RecentLimit = 40;
    private readonly List<string> _recent = new();
    private CancellationTokenSource? _notice;
    private RecordingControlWindow? _recordingControls;
    internal IReadOnlyList<string> RecentFiles => _recent;
    internal event Action? RecentFilesChanged;
    internal event Action? PresentationChanged;
    internal event Action? ShortcutStatusChanged;
    private HwndSource? _source;
    private bool? _shortcutsEnabled;
    private IntPtr _hwnd;
    private bool _disposed, _presenting;
    private Task _presentationTask = Task.CompletedTask;

    private readonly Queue<CaptureResult> _results = new();
    public ScreenCaptureService Service { get; }
    public CaptureWindow? SelectedWindow { get; set; }
    public string ShortcutStatus { get; private set; } = "快捷键等待初始化";
    public bool IsPresenting => _presenting;
    public Task WaitForResultsAsync() => _presentationTask;

    public CaptureCoordinator(MainWindow owner)
    {
        _owner = owner;
        Service = new(owner.Dispatcher);
        Service.Notification += OnNotification;
        Service.Completed += OnComplete;
        Service.Changed += RecordingStateChanged;
        Service.Failed += error => MessageBoxDialog.ShowError(error, "截屏录屏失败");
        // Only future newly registered owned games are eligible. Never silently capture external apps.
        foreach (var game in owner.ProcessManager.OwnedRunning) _seenGames.Add(game.SessionId);
        owner.ProcessManager.Changed += GamesChanged;
        if (new WindowInteropHelper(owner).Handle != IntPtr.Zero) RegisterShortcuts();
        else owner.SourceInitialized += SourceInitialized;
    }
    private void SourceInitialized(object? sender, EventArgs e) => RegisterShortcuts();
    private void RegisterShortcuts()
    {
        _hwnd = new WindowInteropHelper(_owner).Handle;
        _source = HwndSource.FromHwnd(_hwnd); _source?.AddHook(Hook);
        ApplyShortcutPreference(_owner.ConfigService.Config.Capture.EnableGlobalShortcuts);
    }
    internal void ApplyShortcutPreference(bool enabled)
    {
        if (_disposed || _hwnd == IntPtr.Zero || _shortcutsEnabled == enabled) return;
        if (_shortcutsEnabled == true) ReleaseShortcuts();
        _shortcutsEnabled = enabled;
        if (!enabled)
            ShortcutStatus = Loc.T("Str_Capture_ShortcutsDisabled", "全局快捷键已关闭。");
        else
        {
            var unavailable = new List<string>();
            if (!CaptureNative.RegisterHotKey(_hwnd, 0x5843, 0x4006, 0x77)) unavailable.Add("F8");
            if (!CaptureNative.RegisterHotKey(_hwnd, 0x5841, 0x4006, 0x78)) unavailable.Add("F9");
            if (!CaptureNative.RegisterHotKey(_hwnd, 0x5842, 0x4006, 0x79)) unavailable.Add("F10");
            ShortcutStatus = Loc.T("Str_Capture_ShortcutGuide", "按住 Ctrl + Shift，再按 F8 暂停或继续，F9 开始或停止录屏，F10 截图。");
            if (unavailable.Count > 0)
                ShortcutStatus += " " + Loc.F("Str_Capture_ShortcutConflict", "以下组合键已被占用：{0}。可使用页面按钮。", string.Join(" / ", unavailable));
        }
        ShortcutStatusChanged?.Invoke();
    }
    private void ReleaseShortcuts()
    {
        CaptureNative.UnregisterHotKey(_hwnd, 0x5841);
        CaptureNative.UnregisterHotKey(_hwnd, 0x5842);
        CaptureNative.UnregisterHotKey(_hwnd, 0x5843);
    }
    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_shortcutsEnabled == true && msg == 0x312 && wParam.ToInt32() is 0x5841 or 0x5842 or 0x5843)
        {
            handled = true;
            if (wParam.ToInt32() == 0x5843) { Service.ToggleRecordingPause(); return IntPtr.Zero; }
            bool video = wParam.ToInt32() == 0x5841;
            if (Service.IsBusy) { if (video) Service.Stop(); }
            else if (!_presenting) _ = StartAsync(_owner.ConfigService.Config.Capture, video, SelectedWindow);
        }
        return IntPtr.Zero;
    }
    public async Task StartAsync(CaptureSettings settings, bool video, CaptureWindow? target = null, GameProcessInfo? game = null)
    {
        if (_disposed || _presenting) return;
        try { await Service.StartAsync(settings, video, target, game); }
        catch (Exception ex) { MessageBoxDialog.ShowError(ex.Message, "无法开始截屏录屏"); }
    }
    private void GamesChanged()
    {
        if (_disposed) return;
        foreach (var game in _owner.ProcessManager.OwnedRunning)
        {
            if (!_seenGames.Add(game.SessionId)) continue;
            if (!_owner.ConfigService.Config.Capture.AutoRecordGame || Service.IsBusy || _presenting) continue;
            _ = StartAsync(_owner.ConfigService.Config.Capture, true, game: game);
        }
    }
    private void OnNotification(CaptureEvent kind, CaptureSettings s)
    {
        if (_disposed) return;
        if (kind == CaptureEvent.Started) _notice?.Cancel();
        if (kind == CaptureEvent.Started && s.ShowRecordingControls)
        {
            try
            {
                var controls = new RecordingControlWindow(Service);
                _recordingControls = controls;
                controls.Closed += (_, _) => { if (ReferenceEquals(_recordingControls, controls)) _recordingControls = null; };
                controls.ShowForScope(s.Scope);
            }
            catch (Exception ex) { ErrorPresenter.LogFallback("打开录屏控制条失败", ex); }
        }
        if (kind == CaptureEvent.Stopped)
        {
            _recordingControls?.Close();
            _notice?.Cancel(); // Drop a delayed "started" toast even if stop notices are disabled.
        }
        string? text = kind switch
        {
            CaptureEvent.Started when s.NotifyStarted => s.StartedText,
            CaptureEvent.Stopped when s.NotifyStopped => s.StoppedText,
            CaptureEvent.Screenshot when s.NotifyScreenshot && s.ScreenshotCount == 1 => s.ScreenshotText,
            _ => null
        };
        if (text != null) _ = ShowNoticeAsync(text, s, kind == CaptureEvent.Started);
    }
    private void RecordingStateChanged()
    {
        if (_recordingControls == null) return;
        if (!Service.IsBusy || !Service.CanPauseRecording) _recordingControls.Close();
        else _recordingControls.Refresh();
    }
    private async Task ShowNoticeAsync(string text, CaptureSettings settings, bool whileRecording = false)
    {
        _notice?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _notice = cancellation;
        CaptureNotificationWindow? toast = null;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(settings.NotificationDelaySeconds), cancellation.Token);
            if (_disposed || (whileRecording && !Service.CanPauseRecording)) return;
            toast = new CaptureNotificationWindow(text);
            toast.Show();
            await Task.Delay(TimeSpan.FromSeconds(settings.NotificationDurationSeconds), cancellation.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ErrorPresenter.LogFallback("显示录屏状态失败", ex); }
        finally
        {
            toast?.Close();
            if (ReferenceEquals(_notice, cancellation)) _notice = null;
        }
    }
    private void OnComplete(CaptureResult result)
    {
        if (_disposed) return;
        if (!result.Video && result.Settings.NotifyScreenshot && result.Settings.ScreenshotCount > 1)
            _ = ShowNoticeAsync($"{result.Settings.ScreenshotText} · {result.Files.Count} 张", result.Settings);
        _results.Enqueue(result);
        if (_presenting) return;
        _presentationTask = PresentResultsAsync();
    }
    private async Task PresentResultsAsync()
    {
        _presenting = true;
        PresentationChanged?.Invoke();
        await Task.Yield();
        try
        {
            while (_results.TryDequeue(out var saved))
            {
                var paths = saved.Files.ToList();
                string? moveError = saved.Settings.AskSaveLocation ? await PickDestinationsAsync(paths) : null;
                // Only the latest items need to reach the UI, even after a 1000-frame burst.
                var newest = paths.AsEnumerable().Reverse().Concat(_recent).Distinct(StringComparer.OrdinalIgnoreCase).Take(RecentLimit).ToArray();
                _recent.Clear();
                _recent.AddRange(newest);
                RecentFilesChanged?.Invoke();
                string? clipboardError = null;
                try
                {
                    if (saved.Video && saved.Settings.CopyRecordingFile)
                    {
                        await CopyFilesAsync(paths);
                    }
                    else if (!saved.Video && saved.Settings.CopyLastScreenshot)
                    {
                        await CopyScreenshotAsync(paths[^1]);
                    }
                }
                catch (Exception ex) { clipboardError = "文件已保存，复制到剪贴板失败：" + ex.Message; }
                bool warning = saved.Error != null || moveError != null || clipboardError != null;
                if (!saved.Settings.ShowCompletionDialog && !warning) continue;
                var folders = paths.Select(p => Path.GetDirectoryName(p)!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                string message = $"{(saved.Video ? "录屏" : "截屏")}已保存，共 {paths.Count} 个文件。\n\n" + string.Join("\n", folders)
                    + (saved.Error == null ? "" : "\n\n部分处理未完成：" + saved.Error)
                    + (moveError == null ? "" : "\n\n" + moveError)
                    + (clipboardError == null ? "" : "\n\n" + clipboardError)
                    + "\n\n是否打开保存文件夹查看？";
                if (MessageBoxDialog.Show(message, "捕获文件已保存", warning ? XclMessageKind.Warning : XclMessageKind.Success, XclMessageButtons.YesNo) == true)
                    foreach (string folder in folders)
                        try { ShellLocationService.OpenDirectory(folder); }
                        catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, "无法打开文件夹"); }
            }
        }
        catch (Exception ex) { MessageBoxDialog.ShowWarning("文件已保留在默认保存目录。" + ex.Message, "保存结果提示失败"); }
        finally { _presenting = false; PresentationChanged?.Invoke(); }
    }
    internal static async Task CopyScreenshotAsync(string path)
    {
        var limit = (Application.Current?.MainWindow as MainWindow)?.ConfigService.Config.Capture.MemoryLimitMb ?? 2048;
        var image = await Task.Run(() =>
        {
            using (var metadata = File.OpenRead(path))
            {
                var info = BitmapFrame.Create(metadata, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
                var size = new System.Drawing.Size(info.PixelWidth, info.PixelHeight);
                // WIC decoding and the clipboard DIB can each require a complete frame.
                CaptureMemoryBudget.Require(2 * CaptureMemoryBudget.BgraBytes(size), CaptureMemoryBudget.AvailableBytes(limit));
            }
            using var stream = File.OpenRead(path);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        });
        await WriteClipboardAsync(() => Clipboard.SetImage(image));
    }

    internal static Task CopyFilesAsync(IEnumerable<string> paths)
    {
        var files = new StringCollection();
        files.AddRange(paths.ToArray());
        return WriteClipboardAsync(() => Clipboard.SetFileDropList(files));
    }

    private static async Task WriteClipboardAsync(Action write)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { write(); return; }
            catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == unchecked((int)0x800401D0) && attempt < 3)
            {
                // Clipboard ownership can be transient while another application closes it.
                await Task.Delay(60 * (attempt + 1));
            }
        }
    }

    private async Task<string?> PickDestinationsAsync(List<string> paths)
    {
        if (paths.Count == 0) return null;
        bool burst = paths.Count > 1;
        string destination;
        if (burst)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = $"选择 {paths.Count} 张截图的保存文件夹（取消将保留原位置）",
                InitialDirectory = Path.GetDirectoryName(paths[0])
            };
            if (dialog.ShowDialog(_owner) != true) return null;
            destination = dialog.FolderName;
        }
        else
        {
            string ext = Path.GetExtension(paths[0]);
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "另存捕获文件（取消将保留原位置）", FileName = Path.GetFileName(paths[0]),
                InitialDirectory = Path.GetDirectoryName(paths[0]), DefaultExt = ext,
                Filter = $"捕获文件 (*{ext})|*{ext}", AddExtension = true, OverwritePrompt = true
            };
            if (dialog.ShowDialog(_owner) != true) return null;
            destination = dialog.FileName;
            if (!string.Equals(Path.GetExtension(destination), ext, StringComparison.OrdinalIgnoreCase))
                return $"所选文件名的扩展名应为 {ext}，原文件已保留。";
        }
        int failures = 0;
        string? lastError = null;
        for (int i = 0; i < paths.Count; i++)
        {
            string source = paths[i];
            string final = burst ? Path.Combine(destination, Path.GetFileName(source)) : destination;
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(final), StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                await CopySavedFileAsync(source, final, !burst);
                paths[i] = final;
            }
            catch (Exception ex) { failures++; lastError = ex.Message; }
        }
        return failures > 0 ? $"有 {failures} 个文件保留在原位置。{lastError}" : null;
    }
    private static async Task CopySavedFileAsync(string source, string destination, bool overwrite)
    {
        string staged = Path.Combine(Path.GetDirectoryName(destination)!, $".xcl2-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true))
            await using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            {
                await input.CopyToAsync(output);
                await output.FlushAsync();
            }
            File.Move(staged, destination, overwrite);
            File.Delete(source);
        }
        finally { if (File.Exists(staged)) File.Delete(staged); }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _notice?.Cancel(); _recordingControls?.Close();
        Service.Changed -= RecordingStateChanged;
        _owner.ProcessManager.Changed -= GamesChanged; _owner.SourceInitialized -= SourceInitialized;
        _source?.RemoveHook(Hook);
        if (_hwnd != IntPtr.Zero && _shortcutsEnabled == true) ReleaseShortcuts();
    }
}
