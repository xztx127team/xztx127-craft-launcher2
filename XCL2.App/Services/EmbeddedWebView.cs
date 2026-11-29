using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace XCL2.App.Services;

/// <summary>
/// 页面只持有该不引用 WebView2 SDK 类型的接口。SDK 缺失时，页面本身和 Unloaded
/// 仍能被 JIT 编译；实际 SDK 类型只会在用户主动打开网页后的独立调用边界内解析。
/// </summary>
internal interface IEmbeddedWebView : IDisposable
{
    FrameworkElement View { get; }
    Task InitializeAsync();
    void Navigate(string url);
    bool CancelDownloads();
    bool HasDownloads { get; }
    bool CanGoBack { get; }
    bool CanGoForward { get; }
    void GoBack();
    void GoForward();
    void Reload();
    event Action? StateChanged;
}

internal static class EmbeddedWebView
{
    public const string MissingComponentsMessage =
        "启动器未能加载内置的 WebView2 组件。请确认临时目录可写，或重新下载 XCL2.exe。你也可以使用系统浏览器继续。";

    /// <summary>按本程序编译时引用的完整程序集名称探测，兼容普通发布和单文件发布。</summary>
    public static bool TryCheckComponents(out string? detail)
    {
        try
        {
            var references = typeof(EmbeddedWebView).Assembly.GetReferencedAssemblies();
            foreach (var name in new[] { "Microsoft.Web.WebView2.Core", "Microsoft.Web.WebView2.Wpf" })
            {
                var reference = references.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
                Assembly.Load(reference ?? new AssemblyName(name));
            }
            detail = null;
            return true;
        }
        catch (Exception ex) when (IsComponentLoadFailure(ex))
        {
            detail = ex.ToString();
            return false;
        }
    }

    public static bool IsComponentLoadFailure(Exception ex) =>
        ex is FileNotFoundException or FileLoadException or BadImageFormatException or DllNotFoundException or TypeLoadException
        || ex.InnerException != null && IsComponentLoadFailure(ex.InnerException);

    // 不能内联：否则 JIT 可能在调用方进入 try/catch 之前加载 SDK 类型。
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static IEmbeddedWebView Create(Action<bool, string> navigationCompleted, bool enableDevTools = false,
        Action<string>? navigationStarting = null, Action<string>? downloadCompleted = null,
        Action<string>? downloadFailed = null, bool mediaDownloadsOnly = true, Action<string>? downloadProgress = null) =>
        new WebViewImplementation(navigationCompleted, enableDevTools, navigationStarting, downloadCompleted, downloadFailed, mediaDownloadsOnly, downloadProgress);

    private sealed class WebViewImplementation : IEmbeddedWebView
    {
        private readonly CompatibleWebView _view;
        private readonly Action<bool, string> _navigationCompleted;
        private readonly bool _enableDevTools;
        private readonly Action<string>? _navigationStarting;
        private readonly Action<string>? _downloadCompleted;
        private readonly Action<string>? _downloadFailed;
        private readonly Action<string>? _downloadProgress;
        private sealed record PendingDownload(EventHandler<object> Handler, EventHandler<object> ProgressHandler, string Temporary, string Destination, IDisposable Ownership);
        private readonly Dictionary<CoreWebView2DownloadOperation, PendingDownload> _downloads = new();
        private readonly HashSet<CancellationTokenSource> _startingDownloads = new();
        private readonly bool _mediaDownloadsOnly;
        private ulong? _latestNavigationId;
        private bool _disposed;
        private bool _subscribed;

        public WebViewImplementation(Action<bool, string> navigationCompleted, bool enableDevTools,
            Action<string>? navigationStarting, Action<string>? downloadCompleted, Action<string>? downloadFailed, bool mediaDownloadsOnly, Action<string>? downloadProgress)
        {
            _navigationCompleted = navigationCompleted;
            _enableDevTools = enableDevTools;
            _navigationStarting = navigationStarting;
            _downloadCompleted = downloadCompleted;
            _downloadFailed = downloadFailed;
            _mediaDownloadsOnly = mediaDownloadsOnly;
            _downloadProgress = downloadProgress;
            _view = new CompatibleWebView
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                MinHeight = 560
            };
        }

        public FrameworkElement View => _view;
        public bool HasDownloads => _downloads.Count > 0 || _startingDownloads.Count > 0;
        public bool CanGoBack => _subscribed && _view.CoreWebView2.CanGoBack;
        public bool CanGoForward => _subscribed && _view.CoreWebView2.CanGoForward;
        public event Action? StateChanged;
        public void GoBack() => _view.CoreWebView2.GoBack();
        public void GoForward() => _view.CoreWebView2.GoForward();
        public void Reload() => _view.CoreWebView2.Reload();

        private void OnHistoryChanged(object? sender, object e) => StateChanged?.Invoke();

        public async Task InitializeAsync()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await _view.EnsureCoreWebView2Async();
            // 初始化期间页面可能已经切换。不能访问已释放的 CoreWebView2，也不能复活页面。
            ObjectDisposedException.ThrowIf(_disposed, this);
            _view.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            _view.CoreWebView2.Settings.AreDevToolsEnabled = _enableDevTools;
            _view.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
            _view.CoreWebView2.NavigationStarting += OnNavigationStarting;
            if (_downloadCompleted != null) _view.CoreWebView2.DownloadStarting += OnDownloadStarting;
            _view.CoreWebView2.HistoryChanged += OnHistoryChanged;
            _subscribed = true;
            StateChanged?.Invoke();
        }

        // WebView2 handles blob: exports as well as ordinary HTTP downloads. Keep the
        // native save dialog outside the WebView event stack using a deferral.
        private async void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
        {
            CoreWebView2Deferral? deferral = null;
            IDisposable? ownership = null;
            string? temporary = null;
            using var cancellation = new CancellationTokenSource();
            _startingDownloads.Add(cancellation);
            StateChanged?.Invoke();
            try
            {
                deferral = e.GetDeferral();
                e.Handled = true;
                var destination = await _view.Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed || cancellation.IsCancellationRequested) return null;
                    var suggested = Path.GetFileName(e.ResultFilePath);
                    if (_mediaDownloadsOnly && !HongheAssetPolicy.IsSupportedDownload(suggested))
                        throw new InvalidDataException("仅支持图片和视频素材下载（PNG/JPG/WebP/GIF/WebM/MP4/MOV）。");
                    if (string.IsNullOrWhiteSpace(suggested)) suggested = "download";
                    var extension = Path.GetExtension(suggested).ToLowerInvariant();
                    var dialog = new Microsoft.Win32.SaveFileDialog
                    {
                        Title = Loc.T("Str_WebDownload_Save", "保存网页下载文件"), FileName = suggested, DefaultExt = extension,
                        Filter = _mediaDownloadsOnly ? $"素材文件 (*{extension})|*{extension}" : "All files (*.*)|*.*",
                        AddExtension = true, OverwritePrompt = true
                    };
                    return dialog.ShowDialog(System.Windows.Window.GetWindow(_view)) == true && !_disposed ? dialog.FileName : null;
                });
                if (destination == null || _disposed || cancellation.IsCancellationRequested) { TryCancel(e); return; }
                // Serialize competing writes, preserve any existing destination on
                // cancellation and publish only after WebView2 reports completion.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                // Filesystem probing and lock creation may touch a slow/removable
                // drive. Keep them outside the WebView/UI event thread.
                ownership = await Task.Run(() => DownloadTargetLock.AcquireAsync(destination, timeout.Token), timeout.Token);
                if (_disposed || cancellation.IsCancellationRequested) { TryCancel(e); return; }
                temporary = destination + ".webpart-" + Guid.NewGuid().ToString("N");
                e.ResultFilePath = temporary;
                TrackDownload(e.DownloadOperation, temporary, destination, ownership);
                ownership = null;
                temporary = null;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                TryCancel(e);
                if (!_disposed) _downloadProgress?.Invoke(Loc.T("Str_WebDownload_Canceled", "网页下载已取消。"));
            }
            catch (Exception ex)
            {
                TryCancel(e);
                if (!_disposed) _downloadFailed?.Invoke(Loc.T("Str_WebDownload_Failed", "网页下载失败：") + ex.Message);
            }
            finally
            {
                _startingDownloads.Remove(cancellation);
                StateChanged?.Invoke();
                ownership?.Dispose();
                if (temporary != null) TryDeleteTemporary(temporary);
                try { deferral?.Dispose(); }
                catch (Exception ex) when (ex is InvalidOperationException or COMException)
                { ErrorPresenter.LogTechnicalDetail("结束网页下载请求：" + ex); }
            }
        }

        private static void TryCancel(CoreWebView2DownloadStartingEventArgs args)
        {
            try { args.Cancel = true; }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            { ErrorPresenter.LogTechnicalDetail("取消已关闭的素材下载请求：" + ex); }
        }

        private void TrackDownload(CoreWebView2DownloadOperation operation, string temporary, string destination, IDisposable ownership)
        {
            EventHandler<object>? handler = null;
            handler = async (_, _) =>
            {
                if (_disposed || !_downloads.TryGetValue(operation, out var pending)) return;
                try
                {
                    var state = operation.State;
                    if (state == CoreWebView2DownloadState.InProgress) return;
                    ForgetDownload(operation, pending);
                    if (state != CoreWebView2DownloadState.Completed)
                    {
                        var reason = operation.InterruptReason;
                        operation.Cancel();
                        if (reason == CoreWebView2DownloadInterruptReason.UserCanceled)
                        {
                            if (!_disposed) _downloadProgress?.Invoke(Loc.T("Str_WebDownload_Canceled", "网页下载已取消。"));
                            return;
                        }
                        throw new IOException(reason.ToString());
                    }
                    var bytesReceived = operation.BytesReceived;
                    var expectedBytes = operation.TotalBytesToReceive;
                    var incompleteMessage = Loc.T("Str_WebDownload_Incomplete", "下载文件不完整，原有文件已保留，请重试。");
                    await Task.Run(() =>
                    {
                        ArchiveImportSafety.CheckLinks(destination);
                        ArchiveImportSafety.CheckLinks(temporary);
                        if (!File.Exists(temporary)) throw new FileNotFoundException("下载文件不存在。", temporary);
                        if (!WebDownloadIntegrity.IsComplete(new FileInfo(temporary).Length, bytesReceived, expectedBytes))
                            throw new InvalidDataException(incompleteMessage);
                        File.Move(temporary, destination, overwrite: true);
                    });
                    if (!_disposed) _downloadCompleted?.Invoke(destination);
                }
                catch (Exception ex)
                {
                    ForgetDownload(operation, pending);
                    if (!_disposed) _downloadFailed?.Invoke(Loc.T("Str_WebDownload_Failed", "网页下载失败：") + ex.Message);
                }
                finally
                {
                    // InProgress returns keep ownership until a terminal event.
                    if (!_downloads.ContainsKey(operation))
                    {
                        TryDeleteTemporary(temporary);
                        ownership.Dispose();
                    }
                }
            };
            long lastProgress = 0;
            EventHandler<object> progressHandler = (_, _) =>
            {
                if (_disposed || _downloadProgress == null) return;
                var now = Environment.TickCount64;
                if (lastProgress != 0 && now - lastProgress < 150) return;
                lastProgress = now;
                try
                {
                    var received = operation.BytesReceived;
                    var total = operation.TotalBytesToReceive;
                    var detail = total is > 0
                        ? $"{received / 1048576.0:0.0} / {total.Value / 1048576.0:0.0} MB · {Math.Clamp(received * 100.0 / total.Value, 0, 100):0}%"
                        : $"{received / 1048576.0:0.0} MB";
                    _downloadProgress(Loc.T("Str_WebDownload_Progress", "正在下载：") + Path.GetFileName(destination) +
                        " · " + detail);
                }
                catch (Exception ex) when (ex is InvalidOperationException or COMException)
                { ErrorPresenter.LogTechnicalDetail("读取网页下载进度：" + ex.Message); }
            };
            var download = new PendingDownload(handler, progressHandler, temporary, destination, ownership);
            _downloads[operation] = download;
            operation.StateChanged += handler;
            operation.BytesReceivedChanged += progressHandler;
            progressHandler(operation, EventArgs.Empty);
            handler(operation, EventArgs.Empty);
        }

        private void ForgetDownload(CoreWebView2DownloadOperation operation, PendingDownload download)
        {
            _downloads.Remove(operation);
            StateChanged?.Invoke();
            try
            {
                operation.StateChanged -= download.Handler;
                operation.BytesReceivedChanged -= download.ProgressHandler;
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            { ErrorPresenter.LogTechnicalDetail("解除网页下载监听：" + ex); }
        }

        private static void TryDeleteTemporary(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { ErrorPresenter.LogTechnicalDetail("清理网页下载临时文件：" + ex.Message); }
        }

        public bool CancelDownloads()
        {
            if (_disposed) return false;
            var starting = _startingDownloads.ToArray();
            foreach (var cancellation in starting) cancellation.Cancel();
            var pending = _downloads.Keys.ToArray();
            foreach (var operation in pending)
            {
                try { operation.Cancel(); }
                catch (Exception ex) when (ex is InvalidOperationException or COMException)
                { ErrorPresenter.LogTechnicalDetail("取消网页下载：" + ex.Message); }
            }
            return starting.Length > 0 || pending.Length > 0;
        }

        public void Navigate(string url)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _latestNavigationId = null;
            _view.CoreWebView2.Navigate(url);
        }

        private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (_disposed) return;
            _latestNavigationId = e.NavigationId;
            _navigationStarting?.Invoke(e.Uri);
        }

        private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            // 被后一次导航替换的完成事件不能覆盖当前页的成功/失败状态。
            if (!_disposed && _latestNavigationId == e.NavigationId)
                _navigationCompleted(e.IsSuccess, e.WebErrorStatus.ToString());
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var cancellation in _startingDownloads.ToArray()) cancellation.Cancel();
            try
            {
                if (_subscribed && _view.CoreWebView2 != null)
                {
                    _view.CoreWebView2.HistoryChanged -= OnHistoryChanged;
                    _view.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
                    _view.CoreWebView2.NavigationStarting -= OnNavigationStarting;
                    if (_downloadCompleted != null) _view.CoreWebView2.DownloadStarting -= OnDownloadStarting;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            { ErrorPresenter.LogTechnicalDetail("关闭素材浏览器事件：" + ex); }
            finally
            {
                foreach (var download in _downloads.ToArray())
                {
                    ForgetDownload(download.Key, download.Value);
                    try
                    {
                        if (download.Key.State == CoreWebView2DownloadState.InProgress) download.Key.Cancel();
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or COMException)
                    { ErrorPresenter.LogTechnicalDetail("关闭素材下载：" + ex); }
                    finally
                    {
                        TryDeleteTemporary(download.Value.Temporary);
                        download.Value.Ownership.Dispose();
                    }
                }
                _downloads.Clear();
                _subscribed = false;
                _view.Dispose();
            }
        }
    }
}
