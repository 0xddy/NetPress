using System.Net;
using System.Net.Sockets;

namespace NetPress.Kernel.Networking;

/// <summary>站点下载不可信地址时，将 DNS 检查与实际建立的 TCP 连接绑定到同一组 IP。</summary>
public static class DownloadConnection
{
    /// <summary>只连接公开地址，域名解析包含私有地址时拒绝整个请求。用作直连 HTTP 处理器的连接回调。</summary>
    /// <param name="context">本次连接的目标主机和端口。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已按实际 IP 建立的连接。</returns>
    public static ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ConnectAsync(context, false, null, rejectMixed: true, cancellationToken);
    }

    /// <summary>提前拒绝本机名称、私有 IP 字面量和没有域后缀的名称。请求仍须在连接时核对 DNS。</summary>
    /// <param name="host">已由 URI 解析的主机。</param>
    /// <returns>主机可作为公开地址时为真。</returns>
    public static bool IsPublicHost(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var name = host.Trim('[', ']').TrimEnd('.');
        return IPAddress.TryParse(name, out var literal) ? !IsPrivateAddress(literal) :
            name.Contains('.', StringComparison.Ordinal) && !IsLocalName(name) && !name.EndsWith(".local", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary><c>localhost</c> 与 <c>*.localhost</c>（RFC 6761：一律指本机）。</summary>
    internal static bool IsLocalName(string host)
    {
        var name = host.TrimEnd('.');
        return name.Length == 0 || name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsPrivateAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal || address.IsIPv6Multicast)
            {
                return true;
            }

            Span<byte> bytes = stackalloc byte[16];
            _ = address.TryWriteBytes(bytes, out _);
            var compatible = bytes[..12].IndexOfAnyExcept((byte)0) < 0;
            var nat64 = bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b && bytes[4..12].IndexOfAnyExcept((byte)0) < 0;
            var nat64Local = bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b && bytes[4] == 0x00 && bytes[5] == 0x01;
            var discard = bytes[0] == 0x01 && bytes[1] == 0x00 && bytes[2..8].IndexOfAnyExcept((byte)0) < 0;
            var teredo = bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x00;
            var docsV6 = bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8;
            var sixToFour = bytes[0] == 0x20 && bytes[1] == 0x02;
            return nat64Local || discard || teredo || docsV6 || sixToFour || ((compatible || nat64) && IsPrivateAddress(new IPAddress(bytes[12..])));
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return true;   // 别的地址族一律不连
        }

        Span<byte> v4 = stackalloc byte[4];
        _ = address.TryWriteBytes(v4, out _);
        return v4[0] is 0 or 10 or 127 or >= 224
            || (v4[0] == 100 && v4[1] is >= 64 and <= 127)
            || (v4[0] == 169 && v4[1] == 254)
            || (v4[0] == 172 && v4[1] is >= 16 and <= 31)
            || (v4[0] == 192 && v4[1] == 0 && v4[2] is 0 or 2)
            || (v4[0] == 192 && v4[1] == 168)
            || (v4[0] == 198 && v4[1] is 18 or 19)
            || (v4[0] == 198 && v4[1] == 51 && v4[2] == 100)
            || (v4[0] == 203 && v4[1] == 0 && v4[2] == 113);
    }

    internal static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, bool allowPrivate, Func<IPEndPoint, bool>? treatAsPublic, bool rejectMixed, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host.Trim('[', ']');
        var port = context.DnsEndPoint.Port;
        if (!allowPrivate && (IsLocalName(host) || (rejectMixed && host.TrimEnd('.').EndsWith(".local", StringComparison.OrdinalIgnoreCase))))
        {
            throw new AddressRefusedException(host);
        }

        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, cancellationToken);
        var allowed = allowPrivate ? addresses : [.. addresses.Where(a => treatAsPublic?.Invoke(new IPEndPoint(a, port)) == true || !IsPrivateAddress(a))];
        if (allowed.Length == 0 || (rejectMixed && allowed.Length != addresses.Length))
        {
            throw addresses.Length == 0 ? new IOException($"解析不出 {host} 的地址") : new AddressRefusedException(host);
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>连接时挡下了本机或内网地址。</summary>
/// <param name="host">主机。</param>
internal sealed class AddressRefusedException(string host) : IOException($"{host} 是本机或内网地址")
{
    public string Host { get; } = host;
}
