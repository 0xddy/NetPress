using System.Globalization;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace NetPress.Mail;

/// <summary>把 <see cref="MailMessage"/> 变成 MIME。</summary>
internal static class Mime
{
    public static MimeMessage Build(MailMessage message)
    {
        var mime = new MimeMessage();
        if (message.From is { } from)
        {
            mime.From.Add(Address(from));
        }

        foreach (var to in message.To)
        {
            mime.To.Add(Address(to));
        }

        if (message.ReplyTo is { } replyTo)
        {
            mime.ReplyTo.Add(Address(replyTo));
        }

        mime.Subject = message.Subject;
        var body = new BodyBuilder { TextBody = message.TextBody };
        if (!string.IsNullOrEmpty(message.HtmlBody))
        {
            body.HtmlBody = message.HtmlBody;
        }

        mime.Body = body.ToMessageBody();
        if (!string.IsNullOrEmpty(message.Kind))
        {
            mime.Headers.Add("X-NetPress-Mail", message.Kind);
        }

        return mime;
    }

    private static MailboxAddress Address(MailAddress address) => new(address.Name ?? "", address.Address);
}

/// <summary>SMTP 传输（MailKit）。每封邮件连一次、发完断开；不保持长连接。</summary>
public sealed class SmtpMailTransport : IMailTransport
{
    private readonly MailOptions _options;
    private readonly ILogger<SmtpMailTransport> _logger;

    /// <summary>创建。</summary>
    /// <param name="options">配置。</param>
    /// <param name="logger">日志。</param>
    public SmtpMailTransport(MailOptions options, ILogger<SmtpMailTransport> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "smtp";

    /// <inheritdoc />
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.ResolvedHost);

    /// <inheritdoc />
    public async Task DeliverAsync(MailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var host = _options.ResolvedHost ?? throw new InvalidOperationException("没有配置 SMTP 主机。");
        var mime = Mime.Build(message);
        using var client = new SmtpClient { Timeout = Math.Max(1, _options.TimeoutSeconds) * 1000 };
        var security = _options.Security switch
        {
            MailSecurity.None => SecureSocketOptions.None,
            MailSecurity.StartTls => SecureSocketOptions.StartTls,
            MailSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
            _ when !string.IsNullOrEmpty(_options.UserName) => _options.ResolvedPort == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls,
            _ => SecureSocketOptions.Auto,
        };
        await client.ConnectAsync(host, _options.ResolvedPort, security, cancellationToken);
        if (!string.IsNullOrEmpty(_options.UserName))
        {
            await client.AuthenticateAsync(_options.UserName, _options.Password ?? "", cancellationToken);
        }

        await client.SendAsync(mime, cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
        MailLog.Delivered(_logger, Name, message.Kind, message.To.Count, message.Subject);
    }
}

/// <summary>投递目录传输：每封邮件写成一个 .eml 文件（文件名按时间排序），给开发（没有 SMTP）与端到端测试用。</summary>
public sealed class PickupDirectoryMailTransport : IMailTransport
{
    private readonly MailOptions _options;
    private readonly ILogger<PickupDirectoryMailTransport> _logger;
    private readonly TimeProvider _time;

    /// <summary>创建。</summary>
    /// <param name="options">配置。</param>
    /// <param name="logger">日志。</param>
    /// <param name="time">时钟。</param>
    public PickupDirectoryMailTransport(MailOptions options, ILogger<PickupDirectoryMailTransport> logger, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(time);
        _options = options;
        _logger = logger;
        _time = time;
    }

    /// <inheritdoc />
    public string Name => "pickup";

    /// <inheritdoc />
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.PickupDirectory);

    /// <summary>投递目录的绝对路径。</summary>
    public string Directory => Path.GetFullPath(_options.PickupDirectory ?? throw new InvalidOperationException("没有配置投递目录。"));

    /// <inheritdoc />
    public async Task DeliverAsync(MailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var directory = Directory;
        System.IO.Directory.CreateDirectory(directory);
        var mime = Mime.Build(message);
        var stamp = _time.GetUtcNow().ToString("yyyyMMdd'T'HHmmssfff", CultureInfo.InvariantCulture);
        var path = Path.Combine(directory, $"{stamp}-{Guid.NewGuid():N}.eml");
        await mime.WriteToAsync(path, cancellationToken);
        MailLog.Delivered(_logger, Name, message.Kind, message.To.Count, message.Subject);
    }
}

/// <summary>没有配置传输时的占位：<see cref="IsConfigured"/> 为假，<see cref="IMailer"/> 看到它就不排队。</summary>
public sealed class NullMailTransport : IMailTransport
{
    /// <inheritdoc />
    public string Name => "none";

    /// <inheritdoc />
    public bool IsConfigured => false;

    /// <inheritdoc />
    public Task DeliverAsync(MailMessage message, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("没有配置邮件传输（Mail:Host 或 Mail:PickupDirectory）。");
}

/// <summary>邮件日志。</summary>
internal static partial class MailLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "邮件已投递（{Transport}，{Kind}）：{Recipients} 个收件人，主题「{Subject}」")]
    public static partial void Delivered(ILogger logger, string transport, string? kind, int recipients, string subject);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "邮件没发（{Reason}，{Kind}）：主题「{Subject}」")]
    public static partial void Skipped(ILogger logger, string reason, string? kind, string subject);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "邮件投递失败（第 {Attempt} 次，{Transport}，{Kind}）：{Error}")]
    public static partial void Failed(ILogger logger, int attempt, string transport, string? kind, string error);
}
