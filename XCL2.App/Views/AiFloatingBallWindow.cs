using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class AiFloatingBallWindow : Window, IGlobalWindowTreatmentExempt
{
    private readonly AiFloatingButton _ball = new();
    private readonly Action _positionChanged;
    private readonly Action _closedByUser;
    private bool _hostClosing;
    private bool _closed;
    private bool _positionLocked;

    internal AiFloatingBallWindow(AiFloatingBetaSettings settings, Action openChat,
        Func<System.Windows.Controls.ContextMenu> menu, Action positionChanged, Action closedByUser)
    {
        _positionChanged = positionChanged;
        _closedByUser = closedByUser;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        _ball.BallButton.Focusable = false;
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(KeepForegroundWindow);
        };
        Content = _ball;
        _ball.Margin = new Thickness(6);
        ApplySettings(settings);
        _ball.BallButton.ContextMenu = menu();
        _ball.Clicked += (_, _) => openChat();
        _ = new NativeWindowDragGesture(this, _ball.BallButton, _ => !_positionLocked, () =>
        {
            ClampPosition();
            _positionChanged();
        });
        Loaded += (_, _) => { ClampPosition(); SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged; };
        Closed += (_, _) =>
        {
            _closed = true;
            SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
            if (!_hostClosing) _closedByUser();
        };
        var work = SystemParameters.WorkArea;
        Left = settings.DesktopLeft is { } x && double.IsFinite(x) ? x : work.Right - Width - 22;
        Top = settings.DesktopTop is { } y && double.IsFinite(y) ? y : work.Bottom - Height - 24;
        ClampPosition();
    }

    private static IntPtr KeepForegroundWindow(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmMouseActivate = 0x0021;
        const int maNoActivate = 3;
        if (message != wmMouseActivate) return IntPtr.Zero;
        handled = true;
        return new IntPtr(maNoActivate);
    }

    internal void ApplySettings(AiFloatingBetaSettings settings)
    {
        Topmost = settings.BallTopmost;
        _positionLocked = settings.LockDesktopPosition;
        var size = settings.ButtonSize(desktop: true);
        var resized = Width != size + 12;
        Width = Height = size + 12;
        _ball.ApplySettings(settings, size);
        if (resized && IsLoaded) Dispatcher.BeginInvoke(new Action(() => { if (!_closed) ClampPosition(); }));
    }

    private void ClampPosition()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero && GetWindowRect(handle, out var bounds))
        {
            // Use an actual monitor's pixel work area, not the virtual desktop's bounding rectangle:
            // unequal/offset monitors can leave gaps where a saved ball would be unreachable.
            var work = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
            var x = Math.Clamp(bounds.Left, work.Left, Math.Max(work.Left, work.Right - (bounds.Right - bounds.Left)));
            var y = Math.Clamp(bounds.Top, work.Top, Math.Max(work.Top, work.Bottom - (bounds.Bottom - bounds.Top)));
            SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
            return;
        }
        // Before HWND creation, use a coarse bound; Loaded performs the monitor-aware correction.
        Left = Math.Clamp(Left, SystemParameters.VirtualScreenLeft,
            Math.Max(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width));
        Top = Math.Clamp(Top, SystemParameters.VirtualScreenTop,
            Math.Max(SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height));
    }

    private void DisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_closed || Dispatcher.HasShutdownStarted) return;
        try { _ = Dispatcher.BeginInvoke(new Action(() => { if (!_closed) ClampPosition(); })); }
        catch (InvalidOperationException) { /* dispatcher is shutting down */ }
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    internal void CloseFromHost() { _hostClosing = true; Close(); }
}
