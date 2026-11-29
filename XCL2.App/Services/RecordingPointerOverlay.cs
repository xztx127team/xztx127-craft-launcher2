using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using XCL2.App.Models;

namespace XCL2.App.Services;

// Draws only into encoded frames. No global mouse hook, transparent window or injected overlay.
internal sealed class RecordingPointerOverlay(CaptureSettings settings)
{
    private readonly List<(Point Position, long Time, bool Right)> _clicks = new();
    private readonly Queue<(Point Position, long Time)> _trail = new();
    private bool _leftDown, _rightDown;

    internal void Reset()
    {
        _clicks.Clear();
        _trail.Clear();
        _leftDown = GetAsyncKeyState(1) < 0;
        _rightDown = GetAsyncKeyState(2) < 0;
    }

    internal void Draw(Graphics graphics, Rectangle screenArea, RectangleF frameArea, bool foreground)
    {
        var now = Environment.TickCount64;
        bool left = GetAsyncKeyState(1) < 0, right = GetAsyncKeyState(2) < 0;
        if (foreground && GetPhysicalCursorPos(out var point) && screenArea.Contains(point))
        {
            if (settings.RecordingClickMarks)
            {
                if (left && !_leftDown) _clicks.Add((point, now, false));
                if (right && !_rightDown) _clicks.Add((point, now, true));
            }
            if (settings.RecordingTrail == RecordingTrailMode.Always ||
                settings.RecordingTrail == RecordingTrailMode.WhileDragging && (left || right))
                _trail.Enqueue((point, now));
        }
        _leftDown = left;
        _rightDown = right;
        _clicks.RemoveAll(click => now - click.Time >= settings.ClickMarkerMilliseconds);
        while (_trail.TryPeek(out var first) && (now - first.Time > 220 || _trail.Count > 18)) _trail.Dequeue();
        if (screenArea.IsEmpty || !foreground) return;
        PointF Map(Point p) => new(frameArea.X + (p.X - screenArea.X) * frameArea.Width / screenArea.Width,
            frameArea.Y + (p.Y - screenArea.Y) * frameArea.Height / screenArea.Height);

        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (var (position, time) in _trail)
        {
            var p = Map(position);
            int alpha = Math.Clamp((int)(170 * (1 - (now - time) / 220d)), 0, 170);
            using var brush = new SolidBrush(Color.FromArgb(alpha, 36, 145, 255));
            graphics.FillEllipse(brush, p.X - 3, p.Y - 3, 6, 6);
        }
        foreach (var click in _clicks)
        {
            var p = Map(click.Position);
            float radius = settings.ClickMarkerRadius;
            using var pen = new Pen(click.Right ? Color.DarkOrange : Color.DodgerBlue, 3);
            graphics.DrawEllipse(pen, p.X - radius, p.Y - radius, 2 * radius, 2 * radius);
        }
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool GetPhysicalCursorPos(out Point point);
}
