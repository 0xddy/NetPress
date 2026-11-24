using System.Globalization;

namespace NetPress.Mail;

/// <summary>SMTP 连接的加密方式。</summary>
public enum MailSecurity
{
    /// <summary>按端口自动（465 走 SSL，其余能 STARTTLS 就用）。</summary>
    Auto,

    /// <summary>明文。</summary>
    None,

    /// <summary>STARTTLS。</summary>
    StartTls,

    /// <summary>连接即 SSL / TLS（465）。</summary>
    SslOnConnect,
}

/// <summary>
/// 邮件配置（配置节 <c>Mail</c>）。给了 <see cref="PickupDirectory"/> 就把邮件写成 .eml 文件（开发与测试）；否则给了 <see cref="Host"/> 就走 SMTP；
/// 都没给就不发（只记日志）。<see cref="Host"/> 允许写成 <c>host:port</c> 或 <c>tcp://host:port</c>（Aspire 给 Mailpit 的端点就是这种），端口从里面取。
/// </summary>
public sealed class MailOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Mail";

    /// <summary>SMTP 主机；可带端口。</summary>
    public string? Host { get; set; }

    /// <summary>SMTP 端口；<see cref="Host"/> 里带了端口以那个为准。缺省 587。</summary>
    public int Port { get; set; } = 587;

    /// <summary>登录名；空为不登录。</summary>
    public string? UserName { get; set; }

    /// <summary>密码。</summary>
    public string? Password { get; set; }

    /// <summary>加密方式。</summary>
    public MailSecurity Security { get; set; } = MailSecurity.Auto;

    /// <summary>缺省发件地址；空为 <c>noreply@{站点域名}</c>。</summary>
    public string? FromAddress { get; set; }

    /// <summary>缺省发件人显示名；空为站点名。</summary>
    public string? FromName { get; set; }

    /// <summary>投递目录：设了就不连 SMTP，每封邮件写成一个 .eml 文件。</summary>
    public string? PickupDirectory { get; set; }

    /// <summary>连接与发送的超时（秒）。</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>解析出的 SMTP 主机名（去掉协议与端口）。</summary>
    public string? ResolvedHost => Resolve().Host;

    /// <summary>解析出的 SMTP 端口。</summary>
    public int ResolvedPort => Resolve().Port;

    /// <summary>用的是哪种传输：<c>pickup</c> / <c>smtp</c> / <c>none</c>。</summary>
    public string TransportName => !string.IsNullOrWhiteSpace(PickupDirectory) ? "pickup" : !string.IsNullOrWhiteSpace(ResolvedHost) ? "smtp" : "none";

    private (string? Host, int Port) Resolve()
    {
        var raw = Host?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return (null, Port);
        }

        if (raw.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(raw, UriKind.Absolute, out var uri))
        {
            return (uri.Host, uri.Port > 0 ? uri.Port : Port);
        }

        if (raw.StartsWith('['))
        {
            var close = raw.IndexOf(']');
            if (close > 1)
            {
                var host = raw[..(close + 1)];
                if (close == raw.Length - 1)
                {
                    return (host, Port);
                }

                if (raw[close + 1] == ':' && int.TryParse(raw[(close + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out var bracketPort))
                {
                    return (host, bracketPort);
                }
            }
        }

        var firstColon = raw.IndexOf(':');
        var colon = raw.LastIndexOf(':');
        if (colon > 0 && colon == firstColon && colon < raw.Length - 1 && int.TryParse(raw[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            return (raw[..colon], port);
        }

        return (raw, Port);
    }
}
