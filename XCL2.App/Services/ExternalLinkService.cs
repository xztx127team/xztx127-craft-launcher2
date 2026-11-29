using System.Diagnostics;
using XCL2.App.Views;

namespace XCL2.App.Services;

/// <summary>只将网页地址交给系统默认浏览器，不启动任意协议或命令。</summary>
public static class ExternalLinkService
{
    public static bool TryGetWebUri(string? address, out Uri? uri)
    {
        uri = null;
        var value = address?.Trim();
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var candidate) ||
            (candidate.Scheme != Uri.UriSchemeHttps && candidate.Scheme != Uri.UriSchemeHttp) ||
            string.IsNullOrWhiteSpace(candidate.Host) || !string.IsNullOrEmpty(candidate.UserInfo)) return false;
        uri = candidate;
        return true;
    }

    internal static void OpenInBrowser(string address)
    {
        if (!TryGetWebUri(address, out var uri)) throw new ArgumentException(Loc.T(
            "Str_Legacy_7c2ba044d7458e8e", "请输入有效的 http / https 网页地址。"), nameof(address));
        using var browser = Process.Start(new ProcessStartInfo(uri!.AbsoluteUri) { UseShellExecute = true });
    }

    public static void Open(string? address)
    {
        try { OpenInBrowser(address ?? ""); }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowWarning(Loc.F("Str_Legacy_0913454baf99ea95", "打开浏览器失败：\n{0}", ex.Message),
                Loc.T("Str_Cs_Error", "错误"));
        }
    }
}
