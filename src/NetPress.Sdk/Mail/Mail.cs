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

    /// <summary>抄送列表；没有为 <see langword="null"/>。</summary>
    public IReadOnlyList<MailAddress>? Cc { get; init; }

    /// <summary>密送列表；没有为 <see langword="null"/>。</summary>
    public IReadOnlyList<MailAddress>? Bcc { get; init; }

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

    /// <summary>可选自定义邮件头（不含标准寻址与内容类型头）；没有为 <see langword="null"/>。</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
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

/// <summary>一次邮件投递成功的回执信息。</summary>
/// <param name="Transport">实际完成投递的传输名或通道标识。</param>
/// <param name="ProviderMessageId">发信服务端或 MIME 返回的消息 ID；无回执时为 <see langword="null"/>。</param>
/// <param name="FallbackUsed">本次投递是否经过主通道失败后的备用通道完成。</param>
public sealed record MailDeliveryResult(string Transport, string? ProviderMessageId = null, bool FallbackUsed = false)
{
    /// <summary>实际投递使用的发件人（当传输或备用通道调整了发件人时回传，便于日志记录真实发件身份）。</summary>
    public MailAddress? EffectiveFrom { get; init; }
}

/// <summary>邮件投递失败异常，可携带实际尝试的传输通道标识以便失败日志精确归类。</summary>
public sealed class MailDeliveryException : Exception
{
    /// <summary>创建投递异常。</summary>
    /// <param name="message">错误说明。</param>
    /// <param name="transport">实际尝试的传输或通道标识；未知为 <see langword="null"/>。</param>
    /// <param name="innerException">底层异常。</param>
    public MailDeliveryException(string message, string? transport = null, Exception? innerException = null)
        : base(message, innerException) => Transport = transport;

    /// <summary>实际尝试的传输或通道标识。</summary>
    public string? Transport { get; }
}

/// <summary>邮件传输：真正把一封邮件送出去（SMTP、投递目录、HTTP 发信商……）。宿主按配置注册，插件可在清单声明 <c>replaces</c> 接管。</summary>
public interface IMailTransport
{
    /// <summary>名字（<c>smtp</c> / <c>pickup</c> / <c>none</c> 或插件通道名），给诊断页与日志。</summary>
    string Name { get; }

    /// <summary>配置是否齐全到能发；不齐全时 <see cref="IMailer"/> 不排队。</summary>
    bool IsConfigured { get; }

    /// <summary>投递。失败抛异常，由任务队列重试。</summary>
    /// <param name="message">邮件（发件人已填好）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    Task DeliverAsync(MailMessage message, CancellationToken cancellationToken = default);

    /// <summary>投递并返回实际使用的通道与服务端回执；默认回落到 <see cref="DeliverAsync"/>。</summary>
    /// <param name="message">邮件（发件人已填好）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>投递回执。</returns>
    async Task<MailDeliveryResult> DeliverWithResultAsync(MailMessage message, CancellationToken cancellationToken = default)
    {
        await DeliverAsync(message, cancellationToken).ConfigureAwait(false);
        return new MailDeliveryResult(Name);
    }
}

/// <summary>宿主按部署配置（<c>Mail:Host</c> / <c>Mail:PickupDirectory</c>）构造的内置默认邮件传输，供接管 <see cref="IMailTransport"/> 的插件在未配置自定义通道时回退复用。</summary>
public interface IHostMailTransport : IMailTransport
{
    /// <summary>宿主配置（<c>Mail:FromAddress</c> / <c>Mail:FromName</c>）指定的默认发件人；未配置时为 <see langword="null"/>。</summary>
    MailAddress? DefaultFrom => null;
}

/// <summary>邮件已排进任务队列后。</summary>
/// <param name="JobId">任务队列 ID。</param>
/// <param name="Message">实际入队的邮件（已补全发件人并经 <see cref="MailHooks.Sending"/> 过滤）。</param>
public sealed record MailQueued(long JobId, MailMessage Message);

/// <summary>投递成功后。</summary>
/// <param name="Message">邮件。</param>
/// <param name="Transport">用的传输名。</param>
public sealed record MailSent(MailMessage Message, string Transport)
{
    /// <summary>关联的任务队列 ID；非队列投递时为 <see langword="null"/>。</summary>
    public long? JobId { get; init; }

    /// <summary>发信服务端或 MIME 返回的消息 ID；无回执时为 <see langword="null"/>。</summary>
    public string? ProviderMessageId { get; init; }

    /// <summary>是否经备用通道完成投递。</summary>
    public bool FallbackUsed { get; init; }
}

/// <summary>投递失败后（每次尝试都报一次）。</summary>
/// <param name="Message">邮件。</param>
/// <param name="Error">错误整句。</param>
/// <param name="Attempt">第几次尝试（从 1 数）。</param>
/// <param name="Final">是不是最后一次（之后不再重试）。</param>
public sealed record MailFailed(MailMessage Message, string Error, int Attempt, bool Final)
{
    /// <summary>关联的任务队列 ID；非队列投递时为 <see langword="null"/>。</summary>
    public long? JobId { get; init; }

    /// <summary>本次尝试使用的传输名。</summary>
    public string? Transport { get; init; }
}

/// <summary>邮件钩子。</summary>
public static class MailHooks
{
    /// <summary>排队前：可改主题、正文、收件人，返回 <see langword="null"/> 就不发（例如换成第三方发信服务的插件）。参数是原邮件。相当于 WordPress 的 <c>wp_mail</c> / <c>pre_wp_mail</c>。</summary>
    public static readonly FilterHook<MailMessage?, MailMessage> Sending = new("mail.sending");

    /// <summary>已排进 <c>mail.send</c> 任务队列后触发，便于邮件日志插件按 <c>JobId</c> 记录排队状态。</summary>
    public static readonly ActionHook<MailQueued> Queued = new("mail.queued");

    /// <summary>投递成功后。相当于 WordPress 的 <c>wp_mail_succeeded</c>。</summary>
    public static readonly ActionHook<MailSent> Sent = new("mail.sent");

    /// <summary>投递失败后。相当于 WordPress 的 <c>wp_mail_failed</c>。</summary>
    public static readonly ActionHook<MailFailed> Failed = new("mail.failed");
}
