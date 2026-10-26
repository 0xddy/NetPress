using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetPress.Kernel.Http;

/// <summary>
/// 客户端地址的统一写法（评论的作者 IP、找回密码 / 注册的限流桶、登录事件）：
/// IPv4 映射的 IPv6 地址（Kestrel 双栈监听时拿到的 <c>::ffff:a.b.c.d</c>）转回 IPv4，IPv6 去掉区域 ID，
/// 再照 WordPress（<c>wp_new_comment</c> 的 <c>preg_replace('/[^0-9a-fA-F:., ]/', '', …)</c>）只留十六进制数字、冒号、点、逗号与空格。
/// 反向代理后面要靠 ASP.NET Core 自带的转发头（环境变量 <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED=true</c>，见部署文档）把 <c>RemoteIpAddress</c> 换成真实来源。
/// </summary>
public static class ClientAddresses
{
    /// <summary>归一一个地址。</summary>
    /// <param name="address">地址（<c>HttpContext.Connection.RemoteIpAddress</c>）；内存请求取不到为 <see langword="null"/>。</param>
    /// <returns>写法；没有地址为 <see langword="null"/>。</returns>
    public static string? Normalize(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        else if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
        {
            // 区域 ID（fe80::1%12）不是地址的一部分：先去掉，免得下面滤掉 % 之后数字粘到地址上
            address = new IPAddress(address.GetAddressBytes());
        }

        return Normalize(address.ToString());
    }

    /// <summary>归一一个写成文字的地址（调用方自己给的，比如命令行）：能解析成地址的按 <see cref="Normalize(IPAddress?)"/>，否则只滤字符。</summary>
    /// <param name="address">地址文字。</param>
    /// <returns>写法；空白或滤完什么都不剩为 <see langword="null"/>。</returns>
    public static string? Normalize(string? address)
    {
        var text = address?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        // ScopeId 只有 IPv6 才有（IPv4 上读它会抛异常）
        if (IPAddress.TryParse(text, out var parsed) && parsed.AddressFamily == AddressFamily.InterNetworkV6 && (parsed.IsIPv4MappedToIPv6 || parsed.ScopeId != 0))
        {
            return Normalize(parsed);
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsAsciiHexDigit(c) || c is ':' or '.' or ',' or ' ')
            {
                builder.Append(c);
            }
        }

        var kept = builder.ToString().Trim();
        return kept.Length == 0 ? null : kept;
    }
}
