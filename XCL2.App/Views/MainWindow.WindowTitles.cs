using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private readonly GameWindowTitleController _gameWindowTitles = new(new NativeGameWindowTitles(), Environment.ProcessId);
    private readonly CancellationTokenSource _windowTitleLifetime = new();
    private CancellationTokenSource? _windowTitlePass;
    private DispatcherTimer? _windowTitleTimer;
    private bool _windowTitlePollRunning, _windowTitlePollPending, _windowTitlesClosed, _hasTrackedGameTitles;
    private string? _lastLauncherTitlePreference, _lastGameTitlePreference;

    private void InitializeWindowTitlePreferences()
    {
        _windowTitleTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            { Interval = TimeSpan.FromSeconds(1) };
        _windowTitleTimer.Tick += WindowTitleTimer_Tick;
        ConfigService.Saved += ApplyWindowTitlePreferences;
        LocalizationService.LanguageChanged += ApplyLauncherWindowTitle;
        ProcessManager.Changed += QueueGameWindowTitleRefresh;
        Closed += WindowTitles_Closed;
        ApplyWindowTitlePreferences();
    }

    private void ApplyLauncherWindowTitle()
    {
        if (_windowTitlesClosed) return;
        if (!Dispatcher.CheckAccess()) { DispatchWindowTitleRefresh(ApplyLauncherWindowTitle); return; }
        var custom = WindowTitlePolicy.Normalize(ConfigService.Config.LauncherWindowTitle);
        // The self-drawn title bar is already bound to Window.Title in MainWindow.xaml.
        if (custom.Length == 0) SetResourceReference(TitleProperty, "Str_Main_WindowTitlePrefix");
        else SetValue(TitleProperty, custom);
        _lastLauncherTitlePreference = custom;
    }

    private void ApplyWindowTitlePreferences()
    {
        if (_windowTitlesClosed) return;
        if (!Dispatcher.CheckAccess()) { DispatchWindowTitleRefresh(ApplyWindowTitlePreferences); return; }
        var custom = WindowTitlePolicy.Normalize(ConfigService.Config.LauncherWindowTitle);
        if (custom != _lastLauncherTitlePreference) ApplyLauncherWindowTitle();
        var gameTitle = WindowTitlePolicy.Normalize(ConfigService.Config.GameWindowTitle);
        if (gameTitle != _lastGameTitlePreference)
        {
            _lastGameTitlePreference = gameTitle;
            _windowTitlePass?.Cancel();
            QueueGameWindowTitleRefresh();
        }
    }

    private void WindowTitleTimer_Tick(object? sender, EventArgs e) => QueueGameWindowTitleRefresh();

    private void DispatchWindowTitleRefresh(Action action)
    {
        if (_windowTitlesClosed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        _ = Dispatcher.BeginInvoke(action, DispatcherPriority.Background);
    }

    private async void QueueGameWindowTitleRefresh()
    {
        if (_windowTitlesClosed) return;
        if (!Dispatcher.CheckAccess()) { DispatchWindowTitleRefresh(QueueGameWindowTitleRefresh); return; }
        if (_windowTitlePollRunning) { _windowTitlePollPending = true; return; }
        var template = WindowTitlePolicy.Normalize(ConfigService.Config.GameWindowTitle);
        // Registration/exit raises Changed, so idle launchers need no polling or empty worker tasks.
        var sessions = ProcessManager.OwnedRunning.Where(game => game.AllowsCustomWindowTitle && !game.IsExternal)
            .Select(game => new GameWindowTitleTarget(game.SessionId, game.Pid,
                game.VersionId, game.AccountLabel, game.IsExternal, game.IsInProcessJvm, game.AllowsCustomWindowTitle,
                () => !game.HasExited)).ToArray();
        if (sessions.Length == 0)
        { _gameWindowTitles.Clear(); _hasTrackedGameTitles = false; _windowTitleTimer?.Stop(); return; }
        if (template.Length == 0 && !_hasTrackedGameTitles)
        { _windowTitleTimer?.Stop(); return; }
        _windowTitleTimer?.Start();
        _windowTitlePollRunning = true;
        _windowTitlePollPending = false;
        using var pass = CancellationTokenSource.CreateLinkedTokenSource(_windowTitleLifetime.Token);
        _windowTitlePass = pass;
        try
        {
            // ObservableCollection and configuration stay on the UI thread; native calls do not.
            var launcherWindow = new WindowInteropHelper(this).Handle;
            _hasTrackedGameTitles = await Task.Run(() =>
            {
                try { _gameWindowTitles.Update(sessions, template, launcherWindow, pass.Token); }
                finally { if (_windowTitleLifetime.IsCancellationRequested) _gameWindowTitles.Clear(); }
                return _gameWindowTitles.HasTrackedWindows;
            });
        }
        catch (OperationCanceledException) when (pass.IsCancellationRequested)
        { _hasTrackedGameTitles = _gameWindowTitles.HasTrackedWindows; }
        catch (Exception error)
        {
            // A title preference must never break game launch or create a toast every second.
            ErrorPresenter.LogFallback("游戏窗口标题更新未完成", error);
        }
        finally
        {
            if (ReferenceEquals(_windowTitlePass, pass)) _windowTitlePass = null;
            _windowTitlePollRunning = false;
            if (_windowTitlesClosed) { _gameWindowTitles.Clear(); _windowTitleLifetime.Dispose(); }
            else if (_windowTitlePollPending) DispatchWindowTitleRefresh(QueueGameWindowTitleRefresh);
            else if (ConfigService.Config.GameWindowTitle.Length == 0 && !_hasTrackedGameTitles) _windowTitleTimer?.Stop();
        }
    }

    private void WindowTitles_Closed(object? sender, EventArgs e)
    {
        _windowTitlesClosed = true;
        _windowTitleLifetime.Cancel();
        _windowTitleTimer?.Stop();
        if (_windowTitleTimer != null) _windowTitleTimer.Tick -= WindowTitleTimer_Tick;
        ConfigService.Saved -= ApplyWindowTitlePreferences;
        LocalizationService.LanguageChanged -= ApplyLauncherWindowTitle;
        ProcessManager.Changed -= QueueGameWindowTitleRefresh;
        Closed -= WindowTitles_Closed;
        if (!_windowTitlePollRunning) { _gameWindowTitles.Clear(); _windowTitleLifetime.Dispose(); }
    }
}
