using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace XCL2.App.Services;

internal static class ShellLocationService
{
    internal static void OpenDirectory(string path)
    {
        var folder = Path.GetFullPath(path);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!Path.IsPathFullyQualified(windows)) throw new PlatformNotSupportedException();
        var start = new ProcessStartInfo(Path.Combine(windows, "explorer.exe"))
        {
            UseShellExecute = false,
            WorkingDirectory = windows
        };
        start.ArgumentList.Add(folder);
        using var explorer = Process.Start(start);
    }

    internal static void SelectFile(string path)
    {
        var file = Path.GetFullPath(path);
        if (!File.Exists(file)) throw new FileNotFoundException(null, file);
        // Ask Explorer to select the item by PIDL, avoiding its /select command grammar.
        Marshal.ThrowExceptionForHR(SHParseDisplayName(file, IntPtr.Zero, out var item, 0, out _));
        try { Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0)); }
        finally { Marshal.FreeCoTaskMem(item); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, IntPtr bindingContext,
        out IntPtr item, uint requestedAttributes, out uint attributes);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr children, uint flags);
}
