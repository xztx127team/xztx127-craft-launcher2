using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class AprilFlagWindow : Window, IGlobalWindowTreatmentExempt
{
    internal AprilFlagWindow(MainWindow host)
    {
        Owner = host;
        Title = "结束愚人节彩蛋";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = Height = 58;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        var icon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M5,27 L5,2 M5,4 Q11,0 17,4 Q22,7 27,3 L27,18 Q22,22 17,19 Q11,15 5,19 Z"),
            Stroke = Brushes.SlateGray, StrokeThickness = 1.5, Fill = Brushes.White, Stretch = Stretch.Uniform,
            Width = 28, Height = 30, IsHitTestVisible = false
        };
        var stop = new Button { Content = icon, Padding = new Thickness(3), ToolTip = "立即结束整蛊（F1）" };
        System.Windows.Automation.AutomationProperties.SetName(stop, Title);
        stop.Click += (_,_) => AprilFoolsUi.OnWhiteFlagClicked(host);
        Content = stop;
        PreviewKeyDown += (_,e) => { if (e.Key == System.Windows.Input.Key.F1) AprilFoolsUi.OnWhiteFlagClicked(host); };
        // Resolve the screen only when created. Window motion never updates the flag's position.
        var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(host).Handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(host);
        Left = screen.Right / dpi.DpiScaleX - Width - 24;
        Top = screen.Bottom / dpi.DpiScaleY - Height - 24;
        Loaded += (_,_) => {
            var handle = new WindowInteropHelper(this).Handle;
            var scale = VisualTreeHelper.GetDpi(this);
            SetWindowPos(handle, IntPtr.Zero, screen.Right - (int)Math.Ceiling((Width+24)*scale.DpiScaleX),
                screen.Bottom - (int)Math.Ceiling((Height+24)*scale.DpiScaleY), 0,0,0x0015);
        };
    }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after,
        int x,int y,int width,int height,uint flags);
}
