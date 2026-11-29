using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class CaptureRegionWindow : Window
{
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    public System.Drawing.Rectangle Selection { get; private set; }

    internal CaptureRegionWindow(System.Drawing.Rectangle screen)
    {
        Title = Loc.T("Str_Capture_PickRegion", "选择截屏区域");
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(72, 0, 0, 0));
        Cursor = Cursors.Cross;
        var canvas = new Canvas { Background = Brushes.Transparent, ClipToBounds = true };
        Content = canvas;
        var rectangle = new Rectangle { Stroke = Brushes.White, StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(40, 120, 186, 255)) };
        canvas.Children.Add(rectangle);
        string instructions = Loc.T("Str_Capture_RegionHelp", "拖动框选  ·  Shift 锁定 16:9  ·  Ctrl 锁定方形  ·  Esc 取消");
        var label = new TextBlock { Text = instructions, Foreground = Brushes.White, Background = Brushes.Black,
            Padding = new Thickness(10, 6, 10, 6), FontSize = 14, TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false };
        canvas.Children.Add(label);
        Canvas.SetLeft(label, 12);
        Canvas.SetTop(label, 12);

        Point start = default;
        bool dragging = false;
        void FitScreen() =>
            SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1), screen.X, screen.Y, screen.Width, screen.Height, 0x0040);
        SourceInitialized += (_, _) => FitScreen();
        Loaded += (_, _) => { FitScreen(); label.MaxWidth = Math.Max(1, canvas.ActualWidth - 24); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; DialogResult = false; }
        };

        System.Drawing.Rectangle UpdateSelection(Point end)
        {
            // Constrain in monitor-local DIPs first, then convert the result to physical pixels.
            double dx = Math.Clamp(end.X, 0, canvas.ActualWidth) - start.X;
            double dy = Math.Clamp(end.Y, 0, canvas.ActualHeight) - start.Y;
            double ratio = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 16d / 9
                : (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? 1 : 0;
            if (ratio > 0)
            {
                double w = Math.Min(Math.Abs(dx), Math.Abs(dy) * ratio);
                dx = Math.CopySign(w, dx);
                dy = Math.CopySign(w / ratio, dy);
            }
            double x = Math.Min(start.X, start.X + dx), y = Math.Min(start.Y, start.Y + dy);
            rectangle.Width = Math.Abs(dx);
            rectangle.Height = Math.Abs(dy);
            Canvas.SetLeft(rectangle, x);
            Canvas.SetTop(rectangle, y);
            var a = canvas.PointToScreen(new Point(x, y));
            var b = canvas.PointToScreen(new Point(x + rectangle.Width, y + rectangle.Height));
            var result = System.Drawing.Rectangle.FromLTRB(
                Math.Clamp((int)Math.Round(a.X) - screen.X, 0, screen.Width),
                Math.Clamp((int)Math.Round(a.Y) - screen.Y, 0, screen.Height),
                Math.Clamp((int)Math.Round(b.X) - screen.X, 0, screen.Width),
                Math.Clamp((int)Math.Round(b.Y) - screen.Y, 0, screen.Height));
            label.Text = $"{result.Width} × {result.Height} px   ·   X {result.X}   Y {result.Y}";
            return result;
        }
        canvas.MouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(canvas);
            dragging = canvas.CaptureMouse();
            if (dragging) UpdateSelection(start);
        };
        canvas.MouseMove += (_, e) => { if (dragging) UpdateSelection(e.GetPosition(canvas)); };
        canvas.MouseLeftButtonUp += (_, e) =>
        {
            if (!dragging) return;
            var result = UpdateSelection(e.GetPosition(canvas));
            dragging = false;
            canvas.ReleaseMouseCapture();
            if (result.Width < 16 || result.Height < 16)
            {
                rectangle.Width = rectangle.Height = 0;
                label.Text = Loc.T("Str_Capture_SmallRegion", "选区至少需要 16 × 16 像素。请重新拖动，或按 Esc 取消。");
                return;
            }
            Selection = result;
            DialogResult = true;
        };
        canvas.LostMouseCapture += (_, _) => dragging = false;
    }
}
