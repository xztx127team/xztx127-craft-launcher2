using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using XCL2.App.Services;
using XCL2.App.Models;

namespace XCL2.App.Views;

internal sealed class RecordingControlWindow : Window, IGlobalWindowTreatmentExempt
{
    private readonly ScreenCaptureService _service;
    private readonly TextBlock _status = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly Button _pause = new() { Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 4, 10, 4) };
    private HwndSource? _source;

    internal RecordingControlWindow(ScreenCaptureService service)
    {
        _service = service;
        Title = Loc.T("Str_Capture_ToolbarTitle", "XCL2 录屏控制");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = 272;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var area = SystemParameters.WorkArea;
        Left = Math.Max(area.Left, area.Right - Width - 12);
        Top = Math.Max(area.Top, area.Bottom - 108);
        var layout = new StackPanel();
        var chrome = new Border { BorderThickness = new Thickness(2, 1, 1, 1), Padding = new Thickness(10), Child = layout };
        chrome.SetResourceReference(Border.BackgroundProperty, "PopupSurfaceBrush");
        chrome.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "InputForegroundBrush");
        _status.ToolTip = Loc.T("Str_Capture_DragToolbar", "拖动以移动录屏控制条");
        _status.Cursor = Cursors.SizeAll;
        _status.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        layout.Children.Add(_status);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(_pause);
        _pause.Click += (_, _) => service.ToggleRecordingPause();
        var stop = new Button { Content = Loc.T("Str_Capture_StopAndSave", "停止并保存"), Padding = new Thickness(10, 4, 10, 4) };
        stop.Click += (_, _) => service.Stop();
        actions.Children.Add(stop);
        layout.Children.Add(actions);
        Content = chrome;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            _source = HwndSource.FromHwnd(hwnd);
            // A click must not give the recorder focus or trigger the "stop on focus loss" guard.
            _source?.AddHook(KeepTargetActive);
            SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x08000000 | 0x80);
        };
        Closed += (_, _) => _source?.RemoveHook(KeepTargetActive);
        Refresh();
    }

    internal void ShowForScope(CaptureScope scope)
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        bool excluded = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && CaptureNative.SetWindowDisplayAffinity(handle, 0x11);
        // A monitor/region recording must not contain its own controls. The hotkeys and the
        // launcher toolbar are still usable when the window manager cannot exclude this window.
        if (scope == CaptureScope.Window || excluded) Show();
        else Close();
    }

    internal void Refresh()
    {
        _status.Text = _service.Status;
        _pause.Content = _service.IsRecordingPaused ? Loc.T("Str_Legacy_e8cb0362837f8d37", "继续") : Loc.T("Str_Legacy_a350489d6d13c69f", "暂停");
        _pause.IsEnabled = _service.CanPauseRecording;
    }

    private static IntPtr KeepTargetActive(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != 0x0021) return IntPtr.Zero;
        handled = true;
        return new IntPtr(3); // WM_MOUSEACTIVATE / MA_NOACTIVATE
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
