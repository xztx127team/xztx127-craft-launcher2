using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Single-frame capture for explicitly selected displays on systems without Windows Graphics Capture.</summary>
internal static class DesktopScreenshotFallback
{
    internal static void Save(CaptureSettings settings, string path, CancellationToken token)
    {
        if (settings.Scope is not (CaptureScope.Display or CaptureScope.Region))
            throw new ArgumentException("此截图方式仅支持显示器和屏幕选区。");
        token.ThrowIfCancellationRequested();

        // Monitor origins can be negative, and individual displays may use different scales.
        // Keep native monitor bounds, cursor coordinates and BitBlt in the same pixel space.
        using var dpi = new PhysicalPixelScope();
        var selected = ResolveDisplay(settings.DisplayDevice);
        var display = selected.Bounds;
        var area = display;
        if (settings.Scope == CaptureScope.Region)
        {
            var region = new Rectangle(settings.RegionX, settings.RegionY, settings.RegionWidth, settings.RegionHeight);
            if (region.Width <= 0 || region.Height <= 0 || !new Rectangle(Point.Empty, display.Size).Contains(region))
                throw new ArgumentException("框选区域已超出所选显示器，请重新框选。");
            region.Offset(display.Location);
            area = region;
        }

        long inputBytes = CaptureMemoryBudget.BgraBytes(area.Size);
        var outputSize = settings.OutputWidth > 0 ? new Size(settings.OutputWidth, settings.OutputHeight) : area.Size;
        long outputBytes = CaptureMemoryBudget.BgraBytes(outputSize);
        long estimate = 16 * CaptureMemoryBudget.MiB + inputBytes + (area.Size == outputSize ? 0 : outputBytes)
            + (settings.NeedsScreenshotProcessing ? outputBytes : 0);
        CaptureMemoryBudget.Require(estimate, CaptureMemoryBudget.AvailableBytes(settings.MemoryLimitMb));
        using var frame = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(frame))
            CopyScreen(graphics, area, settings.ScreenshotCursor ?? settings.IncludeCursor);

        token.ThrowIfCancellationRequested();
        if (ResolveDisplay(settings.DisplayDevice) != selected)
            throw new IOException("截图时显示器布局已改变，请重新选择目标。");
        using var resized = ResizeIfRequested(frame, settings);
        CaptureScreenshotProcessor.Save(settings, resized ?? frame, path, token);
    }

    // Windows Graphics Capture and the GDI fallback resolve the same device on mixed-DPI desktops.
    internal static (nint Handle, Rectangle Bounds) ResolveDisplay(string? device)
    {
        using var dpi = new PhysicalPixelScope();
        nint handle = 0;
        Rectangle bounds = Rectangle.Empty;
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            bool selected = string.IsNullOrEmpty(device) ? (info.Flags & 1) != 0
                : string.Equals(device, info.Device, StringComparison.OrdinalIgnoreCase);
            if (!selected) return true;
            handle = monitor;
            bounds = Rectangle.FromLTRB(info.Bounds.Left, info.Bounds.Top, info.Bounds.Right, info.Bounds.Bottom);
            return false;
        }, 0);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            throw new IOException("所选屏幕已断开或不可访问，请重新选择。");
        return (handle, bounds);
    }

    internal readonly struct PhysicalPixelScope : IDisposable
    {
        private readonly nint _previous;

        public PhysicalPixelScope()
        {
            _previous = 0;
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393)) return;
            _previous = SetThreadDpiAwarenessContext(-4); // Per-monitor v2 (1703+).
            if (_previous == 0) _previous = SetThreadDpiAwarenessContext(-3);
        }

        public void Dispose()
        {
            if (_previous != 0) SetThreadDpiAwarenessContext(_previous);
        }
    }

    internal static void CopyScreen(Graphics graphics, Rectangle area, bool includeCursor)
    {
        nint display = GetDC(0);
        if (display == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取当前桌面。");
        try
        {
            nint target = graphics.GetHdc();
            try
            {
                const uint sourceCopyWithLayers = 0x40CC0020; // SRCCOPY | CAPTUREBLT.
                if (!BitBlt(target, 0, 0, area.Width, area.Height, display, area.Left, area.Top, sourceCopyWithLayers))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取所选屏幕区域。");
                if (includeCursor) DrawPointer(target, area.Location);
            }
            finally { graphics.ReleaseHdc(target); }
        }
        finally { ReleaseDC(0, display); }
    }

    internal static void DrawPointer(nint dc, Point origin)
    {
        var cursor = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref cursor) || cursor.Flags != 1 || cursor.Handle == 0 ||
            !GetIconInfo(cursor.Handle, out var icon)) return;
        try
        {
            // Hotspots can lie outside the selection while part of the cursor remains inside.
            DrawIconEx(dc, cursor.Position.X - origin.X - (int)icon.HotspotX,
                cursor.Position.Y - origin.Y - (int)icon.HotspotY, cursor.Handle, 0, 0, 0, 0, 3);
        }
        finally
        {
            // GetIconInfo copies the bitmaps. Windows owns the cursor handle.
            if (icon.Mask != 0) DeleteObject(icon.Mask);
            if (icon.Color != 0) DeleteObject(icon.Color);
        }
    }

    private static Bitmap? ResizeIfRequested(Bitmap source, CaptureSettings settings)
    {
        if (settings.OutputWidth <= 0 || source.Size == new Size(settings.OutputWidth, settings.OutputHeight))
            return null;
        var image = new Bitmap(settings.OutputWidth, settings.OutputHeight, PixelFormat.Format32bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(image);
            graphics.Clear(Color.Black);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            double scale = Math.Min((double)image.Width / source.Width, (double)image.Height / source.Height);
            var width = Math.Clamp((int)Math.Round(source.Width * scale), 1, image.Width);
            var height = Math.Clamp((int)Math.Round(source.Height * scale), 1, image.Height);
            var target = new Rectangle((image.Width - width) / 2, (image.Height - height) / 2, width, height);
            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(source, target, 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { internal int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        internal int Size;
        internal NativeRect Bounds, WorkArea;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string? Device;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo { internal int Size, Flags; internal nint Handle; internal Point Position; }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo { internal int IsIcon; internal uint HotspotX, HotspotY; internal nint Mask, Color; }

    private delegate bool MonitorCallback(nint monitor, nint dc, nint rectangle, nint userData);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint userData);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(nint cursor, out IconInfo info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
