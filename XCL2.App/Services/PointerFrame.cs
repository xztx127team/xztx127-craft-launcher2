using System.Windows;
using System.Windows.Media;

namespace XCL2.App.Services;

/// <summary>Consume only the latest pointer sample, then stop requesting frames.</summary>
internal sealed class PointerFrame(Action<Point> apply)
{
    private Point _latest;
    private bool _pending;

    internal void Move(Point point)
    {
        _latest = point;
        if (_pending) return;
        _pending = true;
        CompositionTarget.Rendering += Render;
    }

    private void Render(object? sender, EventArgs args)
    {
        Cancel();
        apply(_latest);
    }

    internal void Cancel()
    {
        if (!_pending) return;
        CompositionTarget.Rendering -= Render;
        _pending = false;
    }
}
