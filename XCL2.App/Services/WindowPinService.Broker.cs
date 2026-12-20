using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace XCL2.App.Services;

internal static partial class WindowPinService
{
    internal const string BrokerArgument = "--xcl2-pin-window";
    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
    private static string Channel(Guid key, string suffix) => $@"Local\XCL2.Pin.{key:N}.{suffix}";
    private sealed class Broker : IDisposable
    {
        private readonly Guid key = Guid.NewGuid();
        private readonly EventWaitHandle ready, stop;
        private Process? process;
        internal Broker()
        {
            ready = new EventWaitHandle(false,EventResetMode.ManualReset,Channel(key,"ready"));
            stop = new EventWaitHandle(false,EventResetMode.ManualReset,Channel(key,"stop"));
        }
        internal async Task<bool> StartAsync(KnownWindowInfo target,bool prior)
        {
            if (Environment.ProcessPath is not { } path || !Path.GetFileName(path).Equals("XCL2.exe",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("强制模式请直接运行 XCL2.exe。");
            var start = new ProcessStartInfo(path) { UseShellExecute=true, Verb="runas", WorkingDirectory=AppContext.BaseDirectory };
            foreach (var value in new[] { BrokerArgument, Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                target.Handle.ToInt64().ToString(CultureInfo.InvariantCulture), target.Pid.ToString(CultureInfo.InvariantCulture),
                target.ThreadId.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(Encoding.UTF8.GetBytes(target.WindowClass)),
                key.ToString("N"), prior ? "1" : "0" }) start.ArgumentList.Add(value);
            try { process = await Task.Run(()=>Process.Start(start)); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; }
            if (process==null) return false;
            for (int i=0;i<150 && !process.HasExited;i++)
            {
                if (ready.WaitOne(0)) return true;
                await Task.Delay(50);
            }
            return false;
        }
        internal async Task StopAsync()
        {
            stop.Set();
            if (process!=null) await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
        }
        public void Dispose()
        {
            stop.Set();
            ready.Dispose(); stop.Dispose(); process?.Dispose();
        }
    }

    // Only the exact HWND, class, owner process and thread approved in the launcher are eligible.
    // No plugin code, process commands, arbitrary paths, service installation or persisted credentials.
    internal static int RunBroker(string[] args)
    {
        try
        {
            if (args.Length!=8 || !IsElevated() || !int.TryParse(args[1],out int pid) ||
                !long.TryParse(args[2],out long handle) || !int.TryParse(args[3],out int targetPid) ||
                !uint.TryParse(args[4],out uint thread) || args[5].Length>1500 ||
                !Guid.TryParseExact(args[6],"N",out var key) || args[7] is not ("0" or "1")) return 2;
            using var parent=Process.GetProcessById(pid);
            if (!string.Equals(parent.MainModule?.FileName, Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)) return 3;
            var target = new KnownWindowInfo(new IntPtr(handle), targetPid,"","",false)
            { ThreadId=thread, WindowClass=Encoding.UTF8.GetString(Convert.FromBase64String(args[5])) };
            if (KnownWindowCatalog.IsShellWindowClass(target.WindowClass) || !IsSameWindow(target) || !IsWindowVisible(target.Handle)
                || GetAncestor(target.Handle,2)!=target.Handle) return 4;
            using var ready=EventWaitHandle.OpenExisting(Channel(key,"ready"));
            using var stop=EventWaitHandle.OpenExisting(Channel(key,"stop"));
            bool signaled=false;
            try
            {
                if (parent.HasExited || stop.WaitOne(0) || !TrySetTopmost(target.Handle,true)) return 5;
                for (int i=0;i<25 && IsSameWindow(target) && !IsOnTop(target.Handle);i++) Thread.Sleep(40);
                if (!IsSameWindow(target) || !IsOnTop(target.Handle)) return 6;
                ready.Set(); signaled=true;
                while (!stop.WaitOne(400) && !parent.HasExited && IsSameWindow(target))
                {
                    if (!IsOnTop(target.Handle) && IsWindowVisible(target.Handle) && !IsIconic(target.Handle) && !IsHungAppWindow(target.Handle))
                        TrySetTopmost(target.Handle,true);
                }
                return 0;
            }
            finally
            {
                if (IsSameWindow(target)) TrySetTopmost(target.Handle, (!signaled || parent.HasExited) && args[7]=="1");
            }
        }
        catch { return 7; }
    }
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
}
