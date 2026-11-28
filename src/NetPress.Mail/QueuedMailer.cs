using Microsoft.Extensions.Logging;
using NetPress.Hooks;
using NetPress.Jobs;
using NetPress.Sites;

namespace NetPress.Mail;

/// <summary>任务类型名。</summary>
public static class MailJobs
{
    /// <summary>投递一封邮件（负载是 <see cref="MailMessage"/>）。</summary>
    public const string Send = "mail.send";

    /// <summary>最多尝试几次（含第一次）。</summary>
    public const int MaxAttempts = 5;
}

/// <summary><see cref="IMailer"/> 的实现：过钩子、补发件人、排进任务队列。</summary>
public sealed class QueuedMailer : IMailer
{
    private readonly IJobQueue _jobs;
    private readonly IMailTransport _transport;
    private readonly IHooks _hooks;
    private readonly MailOptions _options;
    private readonly ISiteInfo _site;
    private readonly ILogger<QueuedMailer> _logger;

    /// <summary>创建。</summary>
    /// <param name="jobs">任务队列。</param>
    /// <param name="transport">传输（只看配没配）。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="options">配置。</param>
    /// <param name="site">站点信息（缺省发件人）。</param>
    /// <param name="logger">日志。</param>
    public QueuedMailer(IJobQueue jobs, IMailTransport transport, IHooks hooks, MailOptions options, ISiteInfo site, ILogger<QueuedMailer> logger)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(logger);
        _jobs = jobs;
        _transport = transport;
        _hooks = hooks;
        _options = options;
        _site = site;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<MailSendResult> SendAsync(MailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var filtered = _hooks.Apply(MailHooks.Sending, message, message);
        if (filtered is null)
        {
            MailLog.Skipped(_logger, "被钩子取消", message.Kind, message.Subject);
            return MailSendResult.Skipped("被钩子取消");
        }

        var recipients = filtered.To.Where(static to => !string.IsNullOrWhiteSpace(to.Address)).ToList();
        if (recipients.Count == 0)
        {
            MailLog.Skipped(_logger, "没有收件人", filtered.Kind, filtered.Subject);
            return MailSendResult.Skipped("没有收件人");
        }

        if (!_transport.IsConfigured)
        {
            MailLog.Skipped(_logger, "没有配置邮件传输", filtered.Kind, filtered.Subject);
            return MailSendResult.Skipped("没有配置邮件传输");
        }

        var cc = filtered.Cc?.Where(static addr => !string.IsNullOrWhiteSpace(addr.Address)).ToList();
        var bcc = filtered.Bcc?.Where(static addr => !string.IsNullOrWhiteSpace(addr.Address)).ToList();
        var ready = filtered with
        {
            To = recipients,
            Cc = cc is { Count: > 0 } ? cc : null,
            Bcc = bcc is { Count: > 0 } ? bcc : null,
            From = filtered.From ?? DefaultFrom(),
        };
        var job = await _jobs.EnqueueAsync(MailJobs.Send, ready, cancellationToken: cancellationToken);
        await _hooks.DoAsync(MailHooks.Queued, new MailQueued(job.Id, ready), cancellationToken);
        return MailSendResult.Sent(job.Id);
    }

    /// <summary>缺省发件人：配置里的，否则 <c>noreply@{站点域名}</c>、显示名是站点名。</summary>
    /// <returns>发件人。</returns>
    public MailAddress DefaultFrom()
    {
        var site = _site.Current;
        var name = string.IsNullOrWhiteSpace(_options.FromName) ? site.Name : _options.FromName;
        if (!string.IsNullOrWhiteSpace(_options.FromAddress))
        {
            return new MailAddress(_options.FromAddress, name);
        }

        var host = Uri.TryCreate(site.Url, UriKind.Absolute, out var uri) && uri.HostNameType == UriHostNameType.Dns && !string.IsNullOrWhiteSpace(uri.IdnHost)
            ? uri.IdnHost
            : "localhost";
        return new MailAddress("noreply@" + host, name);
    }
}

/// <summary>任务 <c>mail.send</c>：用传输投递；失败抛出让队列重试，每次都报 <see cref="MailHooks.Failed"/>。</summary>
public sealed class SendMailHandler : IJobHandler<MailMessage>
{
    private readonly IMailTransport _transport;
    private readonly IHooks _hooks;
    private readonly ILogger<SendMailHandler> _logger;

    /// <summary>创建。</summary>
    /// <param name="transport">传输。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="logger">日志。</param>
    public SendMailHandler(IMailTransport transport, IHooks hooks, ILogger<SendMailHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(logger);
        _transport = transport;
        _hooks = hooks;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task HandleAsync(MailMessage payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);
        MailDeliveryResult receipt;
        try
        {
            receipt = await _transport.DeliverWithResultAsync(payload, context.CancellationToken);
        }
        catch (Exception error) when (!(error is OperationCanceledException && context.CancellationToken.IsCancellationRequested))
        {
            var failedTransport = (error as MailDeliveryException)?.Transport ?? _transport.Name;
            MailLog.Failed(_logger, context.Attempt, failedTransport, payload.Kind, error.Message);
            await _hooks.DoAsync(
                MailHooks.Failed,
                new MailFailed(payload, error.Message, context.Attempt, context.Attempt >= MailJobs.MaxAttempts)
                {
                    JobId = context.Job?.Id,
                    Transport = failedTransport,
                },
                context.CancellationToken);
            throw;
        }

        var deliveredMessage = receipt.EffectiveFrom is null ? payload : payload with { From = receipt.EffectiveFrom };
        await _hooks.DoAsync(
            MailHooks.Sent,
            new MailSent(deliveredMessage, receipt.Transport)
            {
                JobId = context.Job?.Id,
                ProviderMessageId = receipt.ProviderMessageId,
                FallbackUsed = receipt.FallbackUsed,
            },
            context.CancellationToken);
    }
}
