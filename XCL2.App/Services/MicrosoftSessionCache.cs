using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

// Never serialize credentials into profiles, backups, portable settings or plugin DTOs.
internal static class MicrosoftSessionCache
{
    private sealed record Session(string Refresh, string? Access, DateTime? Expires, DateTime? Verified);
    private static bool Locate(Account account, out string file, out byte[] entropy)
    {
        file = "";
        entropy = Array.Empty<byte>();
        if (account.Type != AccountType.Microsoft || account.IsGuest || !OperatingSystem.IsWindows() ||
            !Guid.TryParse(account.Uuid, out var uuid) || !Guid.TryParse(account.Id, out var id)) return false;
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root)) return false;
        file = Path.Combine(root, "XCL2", "Sessions", id.ToString("N") + ".bin");
        entropy = Encoding.UTF8.GetBytes($"XCL2/ms/v1/{MicrosoftAuthService.DefaultClientId}/{id:N}/{uuid:N}");
        return true;
    }

    internal static void Restore(Account account)
    {
        if (!Locate(account, out var file, out var entropy) || !File.Exists(file)) return;
        try
        {
            if (new FileInfo(file).Length is <= 0 or > 262144) return;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), entropy, DataProtectionScope.CurrentUser);
            try
            {
                var session = JsonSerializer.Deserialize<Session>(bytes);
                if (session == null || string.IsNullOrWhiteSpace(session.Refresh)) return;
                account.MsRefreshToken = session.Refresh;
                account.MinecraftAccessToken = session.Access;
                account.AccessTokenExpiresAtUtc = session.Expires;
                account.LastVerifiedAtUtc = session.Verified;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or JsonException)
        { LauncherLogService.AppendLine("[登录] 本地会话不可用，已保留账户资料。 " + e.GetType().Name); }
    }

    internal static void Store(Account account)
    {
        if (!Locate(account, out var file, out var entropy) || string.IsNullOrWhiteSpace(account.MsRefreshToken)) return;
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Session(account.MsRefreshToken,
                account.MinecraftAccessToken, account.AccessTokenExpiresAtUtc, account.LastVerifiedAtUtc));
            try
            {
                var encrypted = ProtectedData.Protect(bytes, entropy, DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { stream.Write(encrypted); stream.Flush(true); }
                File.Move(temp, file, true);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        { LauncherLogService.AppendLine("[登录] 无法保存加密会话，本次登录仍然有效。 " + e.GetType().Name); }
        finally { try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    internal static void Forget(Account account)
    {
        if (!Locate(account, out var file, out _)) return;
        File.Delete(file);
        account.MsRefreshToken = account.MinecraftAccessToken = null;
        account.AccessTokenExpiresAtUtc = null;
    }
}
