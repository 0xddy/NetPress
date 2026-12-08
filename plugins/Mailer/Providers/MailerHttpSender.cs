using System.Net;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Localization;
using MimeKit;
using NetPress.Mail;

namespace NetPress.Plugins.Mailer.Providers;

/// <summary>统一的自定义邮件头安全过滤规则（SMTP 与所有 HTTP 发信商共用，阻止寻址与传输保留头注入）。</summary>
internal static class MailerHeaderPolicy
{
    private static readonly HashSet<string> ReservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "From", "To", "Cc", "Bcc", "Reply-To", "Sender", "Return-Path", "Delivered-To", "Received",
        "Subject", "Date", "Message-Id", "Content-Type", "MIME-Version", "Content-Transfer-Encoding",
        "Content-Disposition", "X-NetPress-Mail", "X-SG-EID", "X-SG-ID",
    };

    public static bool IsAllowed(string? headerName)
    {
        var trimmed = headerName?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        if (ReservedHeaders.Contains(trimmed) || trimmed.StartsWith("Resent-", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !trimmed.Any(static c => c < 0x21 || c == ':' || c > 0x7E);
    }

    public static IEnumerable<KeyValuePair<string, string>> Filter(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            yield break;
        }

        foreach (var (key, value) in headers)
        {
            if (!IsAllowed(key))
            {
                continue;
            }

            yield return new KeyValuePair<string, string>(key.Trim(), CleanLine(value));
        }
    }

    public static string CleanLine(string? value) =>
        string.IsNullOrEmpty(value)
            ? ""
            : value.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal).Trim();
}

/// <summary>HTTP 发信商底层请求接口（便于测试替换，避免单测触发外网请求）。</summary>
public interface IMailerHttpSender
{
    Task<MailerHttpResponse> SendAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>精简 HTTP 响应封装。</summary>
public sealed record MailerHttpResponse(HttpStatusCode StatusCode, string Body, IReadOnlyDictionary<string, string> Headers);

/// <summary>默认 HTTP 发信客户端：长生命周期连接池、关闭自动重定向防止 POST 凭据泄露、明确区分单次请求超时与调用方取消。</summary>
public sealed class DefaultMailerHttpSender : IMailerHttpSender, IDisposable
{
    private readonly HttpClient _client;
    private readonly IStringLocalizer? _localizer;

    public DefaultMailerHttpSender(IStringLocalizerFactory? localizers = null)
    {
        _localizer = localizers?.Create(MailerIds.Plugin, "");
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        _client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("NetPress-Mailer/1.0");
    }

    public async Task<MailerHttpResponse> SendAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token);
            var body = await response.Content.ReadAsStringAsync(cts.Token);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in response.Headers)
            {
                headers[h.Key] = string.Join(", ", h.Value);
            }

            return new MailerHttpResponse(response.StatusCode, body, headers);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            const string key = "发信请求超时（超过 {0} 秒）。";
            var seconds = timeout.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            var message = _localizer is not null ? _localizer[key, seconds].Value : string.Format(System.Globalization.CultureInfo.InvariantCulture, key, seconds);
            throw new TimeoutException(message, ex);
        }
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>SMTP 发信底层接口（便于测试隔离）。</summary>
public interface IMailerSmtpSender
{
    Task<string?> SendAsync(MailerConnection connection, string? password, MailMessage message, CancellationToken cancellationToken);
}

/// <summary>基于 MailKit 的通用 SMTP 发信实现（使用显式 SMTP 信封，防止自定义头篡改收发件人）。</summary>
public sealed class MailKitSmtpSender(IStringLocalizerFactory? localizers = null) : IMailerSmtpSender
{
    private readonly IStringLocalizer? _localizer = localizers?.Create(MailerIds.Plugin, "");

    public Task<string?> SendAsync(MailerConnection connection, string? password, MailMessage message, CancellationToken cancellationToken) =>
        SendAsync(connection, password, message, onBeforeSend: null, cancellationToken);

    internal async Task<string?> SendAsync(MailerConnection connection, string? password, MailMessage message, Action? onBeforeSend, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(message);
        if (string.IsNullOrWhiteSpace(connection.SmtpHost))
        {
            const string key = "SMTP 服务器地址未配置。";
            throw new InvalidOperationException(_localizer is not null ? _localizer[key].Value : key);
        }

        var mime = BuildMime(message);
        var (sender, recipients) = BuildEnvelope(message, _localizer);
        using var client = new SmtpClient
        {
            Timeout = Math.Clamp(connection.TimeoutSeconds, 3, 60) * 1000,
        };

        var security = connection.SmtpSecurity switch
        {
            MailerIds.SmtpSecurity.None => SecureSocketOptions.None,
            MailerIds.SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
            MailerIds.SmtpSecurity.Ssl => SecureSocketOptions.SslOnConnect,
            _ when connection.SmtpPort == 465 => SecureSocketOptions.SslOnConnect,
            _ when connection.SmtpAuth => SecureSocketOptions.StartTls,
            _ => SecureSocketOptions.Auto,
        };

        onBeforeSend?.Invoke();
        await client.ConnectAsync(connection.SmtpHost, connection.SmtpPort, security, cancellationToken);
        if (connection.SmtpAuth && !string.IsNullOrEmpty(connection.SmtpUserName))
        {
            await client.AuthenticateAsync(connection.SmtpUserName, password ?? "", cancellationToken);
        }

        await client.SendAsync(mime, sender, recipients, cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
        return mime.MessageId;
    }

    internal static MimeMessage BuildMime(MailMessage message)
    {
        var mime = new MimeMessage();
        if (message.From is { } from)
        {
            mime.From.Add(ToMailbox(from));
        }

        foreach (var to in message.To)
        {
            mime.To.Add(ToMailbox(to));
        }

        if (message.Cc is { Count: > 0 })
        {
            foreach (var cc in message.Cc)
            {
                mime.Cc.Add(ToMailbox(cc));
            }
        }

        if (message.Bcc is { Count: > 0 })
        {
            foreach (var bcc in message.Bcc)
            {
                mime.Bcc.Add(ToMailbox(bcc));
            }
        }

        if (message.ReplyTo is { } replyTo)
        {
            mime.ReplyTo.Add(ToMailbox(replyTo));
        }

        mime.Subject = MailerHeaderPolicy.CleanLine(message.Subject);
        var body = new BodyBuilder { TextBody = message.TextBody };
        if (!string.IsNullOrEmpty(message.HtmlBody))
        {
            body.HtmlBody = message.HtmlBody;
        }

        mime.Body = body.ToMessageBody();
        if (!string.IsNullOrEmpty(message.Kind))
        {
            mime.Headers.Add("X-NetPress-Mail", MailerHeaderPolicy.CleanLine(message.Kind));
        }

        foreach (var (key, value) in MailerHeaderPolicy.Filter(message.Headers))
        {
            mime.Headers.Add(key, value);
        }

        return mime;
    }

    internal static (MailboxAddress Sender, List<MailboxAddress> Recipients) BuildEnvelope(MailMessage message, IStringLocalizer? localizer = null)
    {
        const string missingSenderKey = "邮件缺少发件人地址。";
        var sender = message.From is { } from
            ? ToMailbox(from)
            : throw new InvalidOperationException(localizer is not null ? localizer[missingSenderKey].Value : missingSenderKey);
        var recipients = new List<MailboxAddress>(message.To.Count + (message.Cc?.Count ?? 0) + (message.Bcc?.Count ?? 0));
        foreach (var to in message.To)
        {
            recipients.Add(ToMailbox(to));
        }

        if (message.Cc is { Count: > 0 })
        {
            foreach (var cc in message.Cc)
            {
                recipients.Add(ToMailbox(cc));
            }
        }

        if (message.Bcc is { Count: > 0 })
        {
            foreach (var bcc in message.Bcc)
            {
                recipients.Add(ToMailbox(bcc));
            }
        }

        return (sender, recipients);
    }

    private static MailboxAddress ToMailbox(MailAddress address) =>
        new(MailerHeaderPolicy.CleanLine(address.Name), MailerHeaderPolicy.CleanLine(address.Address));
}
