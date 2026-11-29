using XCL2.App.Services;

namespace XCL2.App.Views;

internal static class TouchOverlayCleanup
{
    // A lost device or a destroyed HWND can fail one cleanup step. Always release the other resources.
    internal static void Run(Action release)
    {
        try { release(); }
        catch (Exception ex) { ErrorPresenter.LogFallback("释放触屏会话资源", ex); }
    }
}
