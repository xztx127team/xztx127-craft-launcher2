using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

public sealed record LogShareHistoryEntry(string Id, string Title, DateTimeOffset UploadedAt, string Url,
    string RawUrl, string ProtectedDeletionToken);

/// <summary>Per Windows user, on this device. No machine fingerprint or remote listing is needed.</summary>
public static class LogShareHistoryService
{
    private static readonly object Gate = new();
    internal static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XCL2", "LogShare");
    private static string HistoryPath => Path.Combine(DirectoryPath, "uploads.json");
    public static IReadOnlyList<LogShareHistoryEntry> Read()
    {
        lock (Gate)
        {
            if (!File.Exists(HistoryPath)) return Array.Empty<LogShareHistoryEntry>();
            if (new FileInfo(HistoryPath).Length > 8 * 1024 * 1024) throw new InvalidDataException("上传历史过大，请备份后检查 uploads.json。");
            return (JsonSerializer.Deserialize<List<LogShareHistoryEntry>>(File.ReadAllText(HistoryPath)) ?? new())
                .Where(x => x != null && IsSafeLink(x.Url) && IsSafeLink(x.RawUrl)).OrderByDescending(x => x.UploadedAt).ToArray();
        }
    }
    internal static void Add(LogShareReceipt receipt, string title)
    {
        lock (Gate)
        {
            var records = Read().Where(x => x.Id != receipt.Id).ToList();
            var protectedToken = string.IsNullOrEmpty(receipt.Token) ? "" : ProtectToken(receipt.Token);
            records.Insert(0, new(receipt.Id, DiagnosticRedactionService.Sanitize(title, 256), DateTimeOffset.UtcNow,
                receipt.Url, receipt.RawUrl, protectedToken));
            Directory.CreateDirectory(DirectoryPath);
            var temp = HistoryPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(records));
                File.Move(temp, HistoryPath, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
    public static bool IsSafeLink(string? link) => Uri.TryCreate(link, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)
        && (uri.Host == "logshare.cn" || uri.Host == "www.logshare.cn" || uri.Host == "api.logshare.cn");

    // Use Windows DPAPI without adding a NuGet dependency. The deletion token never enters logs or previews.
    private static string ProtectToken(string token)
    {
        var bytes = Encoding.UTF8.GetBytes(token);
        var input = new Blob { Size = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
        try
        {
            Marshal.Copy(bytes, 0, input.Data, bytes.Length);
            if (!CryptProtectData(ref input, "XCL2 LogShare deletion token", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var output))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "无法安全保存 LogShare 删除令牌。");
            try
            {
                var encrypted = new byte[output.Size]; Marshal.Copy(output.Data, encrypted, 0, encrypted.Length);
                return Convert.ToBase64String(encrypted);
            }
            finally { LocalFree(output.Data); }
        }
        finally { Array.Clear(bytes); Marshal.FreeHGlobal(input.Data); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob data, string description, IntPtr entropy, IntPtr reserved,
        IntPtr prompt, int flags, out Blob result);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}
