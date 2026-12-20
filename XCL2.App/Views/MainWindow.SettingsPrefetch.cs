using System.Windows;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private void AttachPagePrefetch<T>(System.Windows.Controls.Button button, string key, Func<T> create) where T : UIElement
    {
        DispatcherOperation? queued = null;
        button.MouseEnter += (_, _) =>
        {
            if (queued?.Status == DispatcherOperationStatus.Pending || _uiPerformancePolicy?.CanPrefetch != true) return;
            queued = Dispatcher.InvokeAsync(() =>
            {
                if (_isWindowClosed || _windowCloseCommitted || !button.IsMouseOver ||
                    _pageNavigationCancellation != null || MainContent.Content is T ||
                    _uiPerformancePolicy?.CanPrefetch != true || _uiPerformancePolicy.TryGetPage(key, out _)) return;
                try { _uiPerformancePolicy.RememberPage(key, create()); }
                catch (Exception ex) { LauncherLogService.AppendLine("[页面预加载] " + ex.GetType().Name); }
            }, DispatcherPriority.ApplicationIdle);
        };
        button.MouseLeave += (_, _) => queued?.Abort();
    }

}
