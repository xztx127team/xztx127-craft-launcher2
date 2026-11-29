using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace XCL2.App.Services.Plugins;

/// <summary>The network broker connects only to public addresses, including every redirect.</summary>
internal static class PluginNetworkPolicy
{
    internal static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return bytes[0] is not (0 or 10 or 127) && bytes[0] < 224 &&
                !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127) &&
                !(bytes[0] == 169 && bytes[1] == 254) &&
                !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) &&
                !(bytes[0] == 192 && bytes[1] == 168) &&
                !(bytes[0] == 192 && bytes[1] == 0 && bytes[2] is 0 or 2) &&
                !(bytes[0] == 198 && bytes[1] is 18 or 19) &&
                !(bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) &&
                !(bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113);
        // Global unicast only; exclude documentation, Teredo and 6to4 addresses.
        return address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId == 0 &&
            (bytes[0] & 0xe0) == 0x20 && !(bytes[0] == 0x20 && bytes[1] == 0x02) &&
            !(bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0 && bytes[3] == 0) &&
            !(bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8);
    }
    internal static bool IsPublicHost(string host)
    {
        host = host.TrimEnd('.');
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip)) return IsPublicAddress(ip);
        return Uri.CheckHostName(host) == UriHostNameType.Dns && host.Contains('.') &&
            !host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) &&
            !host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
            !host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) &&
            !host.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase);
    }
    internal static HttpClient CreateClient(TimeSpan timeout, bool allowAutoRedirect = true) =>
        new(CreateHandler(allowAutoRedirect)) { Timeout = timeout };

    internal static SocketsHttpHandler CreateHandler(bool allowAutoRedirect) => new()
        {
            UseCookies = false, UseProxy = false, Credentials = null,
            AllowAutoRedirect = allowAutoRedirect, MaxAutomaticRedirections = 5,
            MaxConnectionsPerServer = 4, ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = async (context, ct) =>
            {
                var host = context.DnsEndPoint.Host;
                if (!IsPublicHost(host)) throw new HttpRequestException("插件网络接口不允许访问本机、局域网或保留地址。");
                var addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
                // Connect to the exact resolved and checked IPs; never resolve the
                // hostname a second time inside Socket.ConnectAsync (DNS rebinding).
                if (addresses.Length == 0 || addresses.Any(address => !IsPublicAddress(address)))
                    throw new HttpRequestException("插件目标域名解析到了受保护网络，已拒绝连接。");
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
}
