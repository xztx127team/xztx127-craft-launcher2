using System.Windows;
using System.Windows.Threading;

namespace XCL2.App.Services;

/// <summary>Discover render windows only for eligible, running Minecraft sessions.</summary>
internal sealed class GameWindowPinMonitor
{
    private readonly HashSet<string> _manualGameChoices = new(StringComparer.Ordinal);
    private readonly NativeGameWindowTitles _gameWindows = new();
    private readonly Window _owner;
    private readonly GameProcessManager _games;
    private readonly ConfigService _config;
    private readonly DispatcherTimer _discoveryTimer;
    private bool _discovering, _closed;

    public GameWindowPinMonitor(Window owner, GameProcessManager games, ConfigService config)
    {
        _owner = owner;
        _games = games;
        _config = config;
        _discoveryTimer = new(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _discoveryTimer.Tick += (_, _) => RefreshGames();
        WindowPinService.Initialize(owner);
        WindowPinService.ManualChoice += OnManualChoice;
        games.Changed += RefreshGames;
        config.Saved += RefreshGames;
        owner.Closed += OnClosed;
        RefreshGames();
    }

    private void OnManualChoice(KnownWindowInfo window)
    {
        // A successful per-window choice takes precedence for the lifetime of the session,
        // including subsequent fullscreen transitions that replace the render HWND.
        if (!_gameWindows.IsGameWindow(window.Handle, window.Pid)) return;
        foreach (var game in _games.OwnedRunning.Where(g => g.Pid == window.Pid && g.AllowsCustomWindowTitle))
            _manualGameChoices.Add(game.SessionId);
    }

    private async void RefreshGames()
    {
        if (_closed) return;
        var owner = _owner;
        if (!owner.Dispatcher.CheckAccess())
        {
            if (!owner.Dispatcher.HasShutdownStarted)
                _ = owner.Dispatcher.BeginInvoke(new Action(RefreshGames), DispatcherPriority.Background);
            return;
        }
        bool enabled = _config.Config.ForceGameWindowsOnTop;
        if (!enabled && _manualGameChoices.Count == 0 && WindowPinService.GamePins.Length == 0)
        {
            _discoveryTimer.Stop();
            return;
        }
        var live = _games.OwnedRunning.Where(g => g.AllowsCustomWindowTitle && !g.IsExternal).ToArray();
        _manualGameChoices.IntersectWith(live.Select(g => g.SessionId));
        var eligible = live.Where(g => enabled && !_manualGameChoices.Contains(g.SessionId)).ToArray();
        foreach (var pin in WindowPinService.GamePins.Where(p =>
                     !eligible.Any(g => g.SessionId == p.GameSession)).ToArray())
            WindowPinService.Release(pin);
        if (eligible.Length == 0)
        {
            _discoveryTimer.Stop();
            return;
        }
        _discoveryTimer.Start();
        if (_discovering) return;
        _discovering = true;
        try
        {
            var tracked = WindowPinService.GamePins;
            var targets = eligible.Select(game => (game, previous: tracked.FirstOrDefault(p =>
                p.GameSession == game.SessionId)?.Target)).ToArray();
            var candidates = await Task.Run(() => targets.Select(t =>
            {
                var handle = t.game.HasExited ? IntPtr.Zero : _gameWindows.Find(t.game.Pid, t.previous?.Handle ?? IntPtr.Zero);
                return (t.game, window: handle != IntPtr.Zero ? WindowPinService.DescribeGameWindow(handle, t.game.Pid) : null);
            }).ToArray());
            if (_closed || !_config.Config.ForceGameWindowsOnTop) return;
            foreach (var (game, window) in candidates)
                if (!game.HasExited && !_manualGameChoices.Contains(game.SessionId) && window != null)
                    WindowPinService.ForceGame(game.SessionId, window);
        }
        catch (Exception error) { ErrorPresenter.LogFallback("游戏窗口置顶状态更新失败", error); }
        finally { _discovering = false; }
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        _closed = true;
        _owner.Closed -= OnClosed;
        _games.Changed -= RefreshGames;
        _config.Saved -= RefreshGames;
        WindowPinService.ManualChoice -= OnManualChoice;
        _discoveryTimer.Stop();
    }
}
