using System.Drawing;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace XCL2.App.Services;

// The SDK projects WinRT graphics types, while creation for an HWND/HMONITOR uses these Win32 interfaces.
internal static class CaptureGraphicsInterop
{
    private static readonly Guid CaptureInteropId = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid CaptureItemId = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid DxgiDeviceId = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");

    internal static unsafe GraphicsCaptureItem CreateItem(nint handle, bool window)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(className, className.Length, out var name));
        nint factory = 0, result = 0;
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, in CaptureInteropId, out factory));
            // IGraphicsCaptureItemInterop follows IUnknown: CreateForWindow, CreateForMonitor.
            var table = *(nint**)factory;
            var create = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)table[window ? 3 : 4];
            var iid = CaptureItemId;
            int hr = create(factory, handle, &iid, &result);
            if (hr == unchecked((int)0x80070005) || (hr >= 0 && result == 0))
                throw new UnauthorizedAccessException("Windows 拒绝捕获所选目标。请检查系统的屏幕捕获权限，或选择允许捕获的窗口。");
            Marshal.ThrowExceptionForHR(hr);
            return MarshalInspectable<GraphicsCaptureItem>.FromAbi(result);
        }
        finally
        {
            if (result != 0) Marshal.Release(result);
            if (factory != 0) Marshal.Release(factory);
            WindowsDeleteString(name);
        }
    }

    internal static IDirect3DDevice CreateDevice()
    {
        // BGRA support is required for a B8G8R8A8 frame pool. WARP also works in virtual machines.
        int hr = D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out var device, out _, out var context);
        if (hr < 0)
        {
            if (context != 0) Marshal.Release(context);
            if (device != 0) Marshal.Release(device);
            hr = D3D11CreateDevice(0, 5, 0, 0x20, 0, 0, 7, out device, out _, out context);
        }
        nint dxgi = 0, inspectable = 0;
        try
        {
            Marshal.ThrowExceptionForHR(hr);
            var iid = DxgiDeviceId;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, ref iid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out inspectable));
            return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
            if (inspectable != 0) Marshal.Release(inspectable);
            if (dxgi != 0) Marshal.Release(dxgi);
            if (context != 0) Marshal.Release(context);
            if (device != 0) Marshal.Release(device);
        }
    }

    internal static Rectangle WindowBounds(nint hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, 9, out var r, Marshal.SizeOf<NativeRect>()) != 0) return Rectangle.Empty;
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out NativeRect bounds, int length);
    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int WindowsCreateString(string source, int length, out nint value);
    [DllImport("combase.dll", ExactSpelling = true)] private static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll", ExactSpelling = true)] private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
    [DllImport("d3d11.dll", ExactSpelling = true)] private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags, nint levels, uint count, uint sdk, out nint device, out int level, out nint context);
    [DllImport("d3d11.dll", ExactSpelling = true)] private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device, out nint inspectable);
}
