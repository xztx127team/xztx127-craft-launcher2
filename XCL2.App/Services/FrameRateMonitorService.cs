using System.Windows;
using System.Windows.Media;

namespace XCL2.App.Services;

public static class FrameRateMonitorService
{
    private static bool _enabled, _sampling, _warned;
    private static TimeSpan? _firstFrame, _lastFrame;
    private static int _intervals;

    public static void SetEnabled(bool enabled)
    {
        if (_enabled == enabled) return;
        _enabled = enabled;
        if (enabled) SampleInteraction();
        else Stop();
    }

    // Sample a bounded window during navigation. An idle WPF window can then stop composing.
    internal static void SampleInteraction()
    {
        if (!_enabled || _sampling || _warned) return;
        _firstFrame = _lastFrame = null;
        _intervals = 0;
        _sampling = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private static void Stop()
    {
        if (!_sampling) return;
        CompositionTarget.Rendering -= OnRendering;
        _sampling = false;
    }

    private static void OnRendering(object? sender, EventArgs args)
    {
        if (Application.Current?.MainWindow is not { IsVisible: true } owner ||
            owner.WindowState == WindowState.Minimized) { Stop(); return; }
        var now = ((RenderingEventArgs)args).RenderingTime;
        if (_lastFrame == now) return;
        _lastFrame = now;
        if (_firstFrame == null) { _firstFrame = now; return; }
        _intervals++;
        var elapsed = (now - _firstFrame.Value).TotalSeconds;
        if (elapsed < 3) return;
        Stop();
        if (_intervals / elapsed >= 30 || !owner.IsActive) return;
        _warned = true;
        owner.Dispatcher.InvokeAsync(() => ToastService.ShowWarning("检测到界面持续掉帧，可在设置页关闭高性能模式以减少动效。"));
    }
}
