using NetPress.Hooks;

namespace NetPress.Mail;

/// <summary>一个收件 / 发件地址。</summary>
/// <param name="Address">邮箱地址。</param>
/// <param name="Name">显示名；没有为 <see langword="null"/>。</param>
public sealed record MailAddress(string Address, string? Name = null);

/// <summary>一封要发的邮件。纯文本正文必填；HTML 正文可选（两者都给时作为多部分邮件发出）。</summary>
public sealed record MailMessage
{
    /// <summary>收件人（至少一个）。</summary>
    public required IReadOnlyList<MailAddress> To { get; init; }

    /// <summary>主题。</summary>
    public required string Subject { get; init; }

    /// <summary>纯文本正文。</summary>
    public required string TextBody { get; init; }

    /// <summary>HTML 正文；没有就只发纯文本。</summary>
    public string? HtmlBody { get; init; }

    /// <summary>发件人；没有用站点配置的缺省发件人。</summary>
    public MailAddress? From { get; init; }

    /// <summary>回复地址。</summary>
    public MailAddress? ReplyTo { get; init; }

    /// <summary>邮件的种类（如 <c>password-reset</c>、<c>new-user</c>、<c>comment-moderation</c>），给钩子与日志认；自由文本。</summary>
    public string? Kind { get; init; }
}

/// <summary><see cref="IMailer.SendAsync"/> 的结果。</summary>
/// <param name="Queued">是否已排进任务队列。</param>
/// <param name="JobId">任务 ID；没排进去为 <see langword="null"/>。</param>
/// <param name="Reason">没排进去的原因（没有配置传输、被钩子取消、没有收件人）；排进去了为 <see langword="null"/>。</param>
public sealed record MailSendResult(bool Queued, long? JobId, string? Reason)
{
    /// <summary>已排队。</summary>
    /// <param name="jobId">任务 ID。</param>
    /// <returns>结果。</returns>
    public static MailSendResult Sent(long jobId) => new(true, jobId, null);

    /// <summary>没发。</summary>
    /// <param name="reason">原因。</param>
    /// <returns>结果。</returns>
    public static MailSendResult Skipped(string reason) => new(false, null, reason);
}

/// <summary>
/// 发邮件的入口（请求作用域）。不直接连 SMTP：先过 <see cref="MailHooks.Sending"/>，再把邮件排进任务队列（<c>mail.send</c>），
/// 由任务工作者用 <see cref="IMailTransport"/> 投递，失败按任务的重试规则重发。没有配置任何传输时邮件只记日志、不排队。
/// </summary>
public interface IMailer
{
    /// <summary>发一封邮件。</summary>
    /// <param name="message">邮件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>排没排进队列。</returns>
    Task<MailSendResult> SendAsync(MailMessage message, CancellationToken cancellationToken = default);
}

/// <summary>邮件传输：真正把一封邮件送出去（SMTP、投递目录……）。宿主按配置挑一个注册成单例。</summary>
public interface IMailTransport
{
    /// <summary>名字（<c>smtp</c> / <c>pickup</c> / <c>none</c>），给诊断页与日志。</summary>
    string Name { get; }

    /// <summary>配置是否齐全到能发；不齐全时 <see cref="IMailer"/> 不排队。</summary>
    bool IsConfigured { get; }

    /// <summary>投递。失败抛异常，由任务队列重试。</summary>
    /// <param name="message">邮件（发件人已填好）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    Task DeliverAsync(MailMessage message, CancellationToken cancellationToken = default);
}

/// <summary>投递成功后。</summary>
/// <param name="Message">邮件。</param>
/// <param name="Transport">用的传输名。</param>
public sealed record MailSent(MailMessage Message, string Transport);

/// <summary>投递失败后（每次尝试都报一次）。</summary>
/// <param name="Message">邮件。</param>
/// <param name="Error">错误整句。</param>
/// <param name="Attempt">第几次尝试（从 1 数）。</param>
/// <param name="Final">是不是最后一次（之后不再重试）。</param>
public sealed record MailFailed(MailMessage Message, string Error, int Attempt, bool Final);

/// <summary>邮件钩子。</summary>
public static class MailHooks
{
    /// <summary>排队前：可改主题、正文、收件人，返回 <see langword="null"/> 就不发（例如换成第三方发信服务的插件）。参数是原邮件。相当于 WordPress 的 <c>wp_mail</c> / <c>pre_wp_mail</c>。</summary>
    public static readonly FilterHook<MailMessage?, MailMessage> Sending = new("mail.sending");

    /// <summary>投递成功后。相当于 WordPress 的 <c>wp_mail_succeeded</c>。</summary>
    public static readonly ActionHook<MailSent> Sent = new("mail.sent");

    /// <summary>投递失败后。相当于 WordPress 的 <c>wp_mail_failed</c>。</summary>
    public static readonly ActionHook<MailFailed> Failed = new("mail.failed");
}
