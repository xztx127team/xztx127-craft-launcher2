using System.Net;
using System.Net.Http;
using System.Collections.Concurrent;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Resolve the saved proxy for each new request, including long-lived download services.</summary>
internal sealed class LauncherNetworkProxy : IWebProxy, ICredentials
{
    private readonly IWebProxy _system = HttpClient.DefaultProxy;
    private readonly ConcurrentDictionary<string, byte> _systemProxyEndpoints = new(StringComparer.OrdinalIgnoreCase);

    internal static bool TryCreateAddress(string? host, int port, string? scheme, out Uri? address)
    {
        address = null;
        host = host?.Trim();
        scheme = scheme?.Trim().ToLowerInvariant();
        if (port is < 1 or > 65535 || scheme is not ("http" or "https" or "socks5") ||
            string.IsNullOrWhiteSpace(host) || host.IndexOfAny(['/', '\\', '@', '?', '#']) >= 0)
            return false;
        // Host is deliberately separate from port; IPv6 literals may be bracketed.
        host = host.Trim('[', ']');
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown) return false;
        try { address = new UriBuilder(scheme, host, port).Uri; return true; }
        catch (UriFormatException) { return false; }
    }

    internal static void ValidateCurrentSettings()
    {
        var config = ConfigService.Active?.Config;
        if (config?.DownloadProxyMode == DownloadProxyMode.Custom &&
            !TryCreateAddress(config.DownloadProxyHost, config.DownloadProxyPort, config.DownloadProxyScheme, out _))
            throw new HttpRequestException("代理设置无效。请在设置中填写有效代理地址和 1–65535 之间的端口号。");
    }

    public Uri? GetProxy(Uri destination)
    {
        var config = ConfigService.Active?.Config;
        if (config?.DownloadProxyMode == DownloadProxyMode.Direct) return null;
        if (config?.DownloadProxyMode != DownloadProxyMode.Custom)
        {
            var systemProxy = _system.IsBypassed(destination) ? null : _system.GetProxy(destination);
            if (systemProxy == destination) return null;
            if (systemProxy != null) _systemProxyEndpoints.TryAdd(systemProxy.GetLeftPart(UriPartial.Authority), 0);
            return systemProxy;
        }
        return TryCreateAddress(config.DownloadProxyHost, config.DownloadProxyPort, config.DownloadProxyScheme, out var proxy)
            ? proxy : destination;
    }

    // Make one decision in GetProxy instead of sampling two different settings while
    // a user saves them. A null proxy selects the direct connection pool.
    public bool IsBypassed(Uri host) => false;

    // The HTTP stack captures this object once. Resolve credentials only for system
    // proxies; never forward Windows/system proxy credentials to a custom endpoint.
    public ICredentials? Credentials { get => this; set { } }
    public NetworkCredential? GetCredential(Uri uri, string authType) =>
        (ConfigService.Active?.Config.DownloadProxyMode is null or DownloadProxyMode.System) &&
        _systemProxyEndpoints.ContainsKey(uri.GetLeftPart(UriPartial.Authority))
            ? _system.Credentials?.GetCredential(uri, authType) : null;
}
