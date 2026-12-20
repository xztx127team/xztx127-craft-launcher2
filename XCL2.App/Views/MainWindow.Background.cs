using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private readonly SemaphoreSlim _wallpaperDecoder = new(1, 1);
    private CancellationTokenSource? _wallpaperRequest;
    private string? _pendingWallpaper;
    private Task<bool?>? _pendingWallpaperTask;
    private string? _backgroundMediaPath;
    private WallpaperImage? _backgroundImage;
    private DispatcherTimer? _animatedBackgroundTimer;
    private int _gifIndex;
    private bool _videoPlaying;
    private bool _backgroundMoves;
    internal bool HasMovingWallpaper => _backgroundMoves;
    internal event Action? WallpaperMotionChanged;

    private static bool IsVideoPath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".wmv" or ".webm" or ".avi";

    internal long WallpaperRevision { get; private set; }
    internal bool WallpaperImportBusy { get; set; }
    internal bool PreferStill => AnimationSettingsService.NoAnimationModeEnabled &&
        AnimationSettingsService.OptimizationPreference == NoAnimationOptimization.Memory;

    internal (int Width, int Height) WallpaperSize()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var screen = System.Windows.Forms.Screen.FromHandle(
            new System.Windows.Interop.WindowInteropHelper(this).Handle).Bounds;
        // Size to the current display, including a later maximize on the same display.
        return (Math.Max(screen.Width, (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX)),
            Math.Max(screen.Height, (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY)));
    }

    private static string? WallpaperPath(string? path) => string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
    private static bool SameWallpaper(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // Superseded requests return null. Their callers must not clear a newer wallpaper or save a stale choice.
    internal Task<bool?> SetBackgroundAsync(string? path, bool force = false)
    {
        try { path = WallpaperPath(path); }
        catch (Exception ex) { ErrorPresenter.LogTechnicalDetail(ex.Message); return Task.FromResult<bool?>(false); }
        if (_isWindowClosed) return Task.FromResult<bool?>(null);
        if (_pendingWallpaperTask is { IsCompleted: false } pending && SameWallpaper(path, _pendingWallpaper))
            return pending;

        if (_wallpaperRequest != null || force || !SameWallpaper(path, _backgroundMediaPath)) CancelWallpaperRequest();
        if (!force && SameWallpaper(path, _backgroundMediaPath)) return Task.FromResult<bool?>(true);
        if (path == null)
        {
            CommitWallpaper(null, null);
            return Task.FromResult<bool?>(true);
        }

        var request = new CancellationTokenSource();
        _wallpaperRequest = request;
        _pendingWallpaper = path;
        return _pendingWallpaperTask = LoadWallpaperAsync(path, request);
    }

    private void CancelWallpaperRequest()
    {
        WallpaperRevision++;
        _wallpaperRequest?.Cancel();
        _wallpaperRequest = null;
        _pendingWallpaper = null;
        _pendingWallpaperTask = null;
    }

    private async Task<bool?> LoadWallpaperAsync(string path, CancellationTokenSource request)
    {
        try
        {
            var size = WallpaperSize();
            var still = PreferStill;
            var token = request.Token;
            await _wallpaperDecoder.WaitAsync(token);
            WallpaperImage? image;
            try
            {
                image = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    if (!IsVideoPath(path)) return WallpaperImage.Read(path, size.Width, size.Height, still, token);
                    if (!File.Exists(path)) throw new FileNotFoundException(null, path);
                    return null;
                }, token);
            }
            finally { _wallpaperDecoder.Release(); }
            if (request.IsCancellationRequested || _isWindowClosed) return null;
            // Clear the completed request before playback policy can queue a full GIF after a mode change.
            _wallpaperRequest = null;
            _pendingWallpaperTask = null;
            CommitWallpaper(path, image);
            return true;
        }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested || _isWindowClosed) return null;
            ErrorPresenter.LogTechnicalDetail($"应用自定义背景失败：{ex}");
            return false;
        }
        finally
        {
            if (ReferenceEquals(_wallpaperRequest, request))
            {
                _wallpaperRequest = null;
                _pendingWallpaperTask = null;
            }
            request.Dispose();
        }
    }

    // Retain the synchronous success/failure contract for existing external callers.
    public bool SetCustomBackgroundImage(string? path)
    {
        try
        {
            path = WallpaperPath(path);
            CancelWallpaperRequest();
            if (SameWallpaper(path, _backgroundMediaPath)) return true;
            var size = WallpaperSize();
            WallpaperImage? image = null;
            if (path != null)
            {
                if (IsVideoPath(path)) { if (!File.Exists(path)) return false; }
                else image = WallpaperImage.Read(path, size.Width, size.Height, PreferStill, CancellationToken.None);
            }
            CommitWallpaper(path, image);
            return true;
        }
        catch (Exception ex) { ErrorPresenter.LogTechnicalDetail($"应用自定义背景失败：{ex}"); return false; }
    }

    internal bool TryApplyImportedWallpaper(long revision, string path, WallpaperImage? image)
    {
        if (_isWindowClosed || _windowCloseCommitted || WallpaperRevision != revision) return false;
        CancelWallpaperRequest();
        CommitWallpaper(path, image);
        return true;
    }

    private void CommitWallpaper(string? path, WallpaperImage? image)
    {
        CloseWallpaperVideo();
        _animatedBackgroundTimer?.Stop();
        _backgroundMediaPath = path;
        _backgroundImage = image;
        _gifIndex = 0;
        CustomBackgroundImageLayer.Source = image?.Frames[0];
        CustomBackgroundImageLayer.Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
        _uiPerformancePolicy?.SetBackgroundIsStatic(image?.Frames.Length == 1);
        ApplyBackgroundPlaybackPolicy();
        bool visible = image != null || CustomBackgroundVideoLayer.Source != null;
        CustomBackgroundTintLayer.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible) RefreshCustomBackgroundVisualEffect();
        else ThemeService.SetCustomBackgroundActive(false);
    }

    private void CloseWallpaperVideo()
    {
        if (CustomBackgroundVideoLayer.Source != null)
        {
            CustomBackgroundVideoLayer.Close();
            CustomBackgroundVideoLayer.Source = null;
        }
        CustomBackgroundVideoLayer.Visibility = Visibility.Collapsed;
        _videoPlaying = false;
    }

    private void ApplyBackgroundPlaybackPolicy()
    {
        if (_isWindowClosed) return;
        var play = !AnimationSettingsService.NoAnimationModeEnabled && IsVisible && WindowState != WindowState.Minimized;
        if (_backgroundImage is { } image)
        {
            if (image.Frames.Length > 1 && PreferStill)
            {
                _backgroundImage = new([image.Frames[_gifIndex]], [], true);
                _gifIndex = 0;
                _uiPerformancePolicy?.SetBackgroundIsStatic(true);
            }
            if (play && image.FirstFrameOnly && _wallpaperRequest == null)
                _ = SetBackgroundAsync(_backgroundMediaPath, force: true);
            if (play && image.Frames.Length > 1)
            {
                if (_animatedBackgroundTimer == null)
                {
                    _animatedBackgroundTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
                    _animatedBackgroundTimer.Tick += AdvanceWallpaperFrame;
                }
                if (!_animatedBackgroundTimer.IsEnabled)
                {
                    _animatedBackgroundTimer.Interval = TimeSpan.FromMilliseconds(image.Delays[_gifIndex]);
                    _animatedBackgroundTimer.Start();
                }
            }
            else _animatedBackgroundTimer?.Stop();
        }
        else if (_backgroundMediaPath != null && IsVideoPath(_backgroundMediaPath))
        {
            if (PreferStill)
            {
                if (CustomBackgroundVideoLayer.Source != null)
                {
                    CloseWallpaperVideo();
                    CustomBackgroundTintLayer.Visibility = Visibility.Collapsed;
                    ThemeService.SetCustomBackgroundActive(false);
                }
            }
            else
            {
                if (CustomBackgroundVideoLayer.Source == null)
                {
                    CustomBackgroundVideoLayer.Source = new Uri(_backgroundMediaPath);
                    ApplyCustomBackgroundVideoFitMode();
                    CustomBackgroundVideoLayer.Visibility = CustomBackgroundTintLayer.Visibility = Visibility.Visible;
                    RefreshCustomBackgroundVisualEffect();
                    if (!play) CustomBackgroundVideoLayer.Pause();
                }
                ApplyCustomBackgroundVideoSound();
                if (play != _videoPlaying)
                {
                    if (play) CustomBackgroundVideoLayer.Play();
                    else CustomBackgroundVideoLayer.Pause();
                    _videoPlaying = play;
                }
            }
        }
        bool moving = _videoPlaying || _animatedBackgroundTimer?.IsEnabled == true;
        if (_backgroundMoves != moving)
        {
            _backgroundMoves = moving;
            WallpaperMotionChanged?.Invoke();
        }
    }

    internal async Task ApplyConfiguredWallpaperAsync(string? path)
    {
        var load = SetBackgroundAsync(path);
        long revision = WallpaperRevision;
        var applied = await load;
        if (revision != WallpaperRevision) return;
        if (applied == false) await SetBackgroundAsync(null);
        else if (applied == true) RefreshCustomBackgroundVisualEffect();
    }

    private async Task LoadStartupWallpaperAsync()
    {
        var config = ConfigService.Config;
        var path = config.CustomBackgroundImagePath;
        var load = SetBackgroundAsync(path);
        long revision = WallpaperRevision;
        if (await load != false || WallpaperRevision != revision || !SameWallpaper(config.CustomBackgroundImagePath, path)) return;
        config.CustomBackgroundImageCandidates.RemoveAll(p => SameWallpaper(p, path));
        config.CustomBackgroundImagePath = null;
        AppearanceRotationService.ResolveBackground(config, out var fallback);
        try { ConfigService.Save(); }
        catch (Exception ex) { ErrorPresenter.LogTechnicalDetail($"保存启动背景配置失败：{ex}"); }
        if (revision == WallpaperRevision) await ApplyConfiguredWallpaperAsync(fallback);
    }

    private void AdvanceWallpaperFrame(object? sender, EventArgs args)
    {
        if (_backgroundImage is not { Frames.Length: > 1 } image) return;
        _gifIndex = (_gifIndex + 1) % image.Frames.Length;
        CustomBackgroundImageLayer.Source = image.Frames[_gifIndex];
        _animatedBackgroundTimer!.Interval = TimeSpan.FromMilliseconds(image.Delays[_gifIndex]);
    }

    private void CustomBackgroundVideoLayer_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (!_videoPlaying || _isWindowClosed || CustomBackgroundVideoLayer.Source == null) return;
        CustomBackgroundVideoLayer.Position = TimeSpan.Zero;
        CustomBackgroundVideoLayer.Play();
    }

    private void CustomBackgroundVideoLayer_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (_isWindowClosed || CustomBackgroundVideoLayer.Source == null) return;
        LauncherLogService.AppendLine("[视频背景] 播放失败：" + e.ErrorException?.Message);
        CommitWallpaper(null, null);
    }
}
