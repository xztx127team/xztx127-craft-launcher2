using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Passive desktop toast. Never grabs focus or changes/blocks the user's cursor.</summary>
internal sealed class CaptureNotificationWindow : Window
{
    internal CaptureNotificationWindow(string text)
    {
        Width = 350; SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; ShowActivated = false; Topmost = true;
        AllowsTransparency = true; Background = Brushes.Transparent; IsHitTestVisible = false;
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(28, 32, 39)), CornerRadius = new CornerRadius(10),
            BorderBrush = new SolidColorBrush(Color.FromRgb(96, 190, 120)), BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(18), Child = new TextBlock
            { Text = text, Foreground = Brushes.White, FontSize = 15, TextWrapping = TextWrapping.Wrap }
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            CaptureNative.MakePassive(hwnd);
            // Windows 10 2004+: omit notification from captured content. Older systems may render black.
            CaptureNative.SetWindowDisplayAffinity(hwnd, 0x11);
        };
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 20; Top = area.Top + 24;
        };
    }
}
