using System.Windows;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private bool _explicitExitRequested;
    private bool _processExitPreparing;
    private bool _processExitKeepRunning;
    private HashSet<GameProcessInfo> _confirmedExitGames = new();
    private HashSet<GameProcessInfo> _confirmedEmbeddedExit = new();

    private void ResetProcessExitChoice()
    {
        _explicitExitRequested = false;
        _touchCloseDecisionHandled = false;
        _touchCloseKeepGameRunning = false;
        _processExitKeepRunning = false;
        _confirmedExitGames.Clear();
        _confirmedEmbeddedExit.Clear();
    }

    /// <summary>Detached games survive launcher exit by default. Only the explicit touch-close choice targets touch games.</summary>
    private bool ConfirmProcessExit()
    {
        var embedded = ProcessManager.OwnedRunning.Where(game => game.IsInProcessJvm).ToArray();
        if (embedded.Any(game => !_confirmedEmbeddedExit.Contains(game)))
        {
            var operation = _requestedExitMode == LauncherExitMode.PreserveGamesForUpdate ? "更新/重启启动器" : "退出启动器";
            if (!MessageBoxDialog.ShowConfirm(
                XCL2.App.Services.Loc.F("Str_Legacy_4c30ba021df8b40c", "当前游戏使用进程内 JVM：\n{0}\n\n{1}会一起结束这些游戏，无法剥离或保留。未保存的世界进度可能丢失。建议取消，在游戏内保存并正常退出后再继续。\n\n确认已经保存，仍要{2}吗？", (string.Join("\n", embedded.Select(game => game.VersionId))), (operation), (operation)),
                XCL2.App.Services.Loc.T("Str_Legacy_9a512bb6c6a16b03", "内嵌游戏会随启动器结束"))) return false;
            _confirmedEmbeddedExit = embedded.ToHashSet();
        }
        // Keyboard/mouse games, servers and externally discovered games are never auto-closed here.
        return true;
    }

    private void ConfirmTouchGamesForExit()
    {
        _confirmedExitGames = ProcessManager.OwnedRunning
            .Where(game => LauncherExitPolicy.ShouldCloseDetachedTouchGame(_requestedExitMode, true, !game.IsExternal, game.TouchModeEnabled, game.IsInProcessJvm)).ToHashSet();
        _processExitKeepRunning = false;
    }

    private bool HasConfirmedProcessesToClose => _requestedExitMode == LauncherExitMode.Normal &&
        !_processExitKeepRunning && !_touchCloseKeepGameRunning && _confirmedExitGames.Any(game => !game.HasExited);

    private async Task CloseConfirmedProcessesAsync()
    {
        var selected = _confirmedExitGames.Where(game => !game.HasExited && !game.IsInProcessJvm && !game.IsExternal).ToArray();
        await Task.WhenAll(selected.Select(game => game.CloseAsync()));
        var failures = selected.Where(game => !game.HasExited).Select(game => game.VersionId).ToArray();
        if (failures.Length > 0)
            throw new InvalidOperationException(XCL2.App.Services.Loc.F("Str_Legacy_7f1cceddd2961425", "以下触屏游戏未能关闭，本次退出已取消。可以先在游戏内保存退出，或选择只关闭启动器并保留独立游戏：\n{0}", (string.Join("\n", failures))));
    }
}
