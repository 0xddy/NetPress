using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Mail;
using NetPress.Plugins.Mailer.Providers;
using NetPress.Sites;

namespace NetPress.Plugins.Mailer;

/// <summary>
/// 邮件插件接管 <see cref="IMailTransport"/> 的核心传输器：
/// 支持多通道选择（精确发件匹配 → 域名发件匹配 → 主通道 → 宿主默认回退）、主备自动故障转移与即时测试诊断。
/// </summary>
public sealed class MailerTransport : IMailTransport
{
    private readonly MailerRuntimeState _runtimeState;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MailerProviderDispatcher _dispatcher;
    private readonly IHostMailTransport? _hostTransport;
    private readonly ILogger<MailerTransport> _logger;
    private readonly IStringLocalizer? _localizer;

    public MailerTransport(
        MailerRuntimeState runtimeState,
        IServiceScopeFactory scopeFactory,
        MailerProviderDispatcher dispatcher,
        ILogger<MailerTransport> logger,
        IHostMailTransport? hostTransport = null,
        IStringLocalizerFactory? localizers = null)
    {
        ArgumentNullException.ThrowIfNull(runtimeState);
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(logger);
        _runtimeState = runtimeState;
        _scopeFactory = scopeFactory;
        _dispatcher = dispatcher;
        _logger = logger;
        _hostTransport = hostTransport;
        _localizer = localizers?.Create(MailerIds.Plugin, "");
    }

    /// <inheritdoc />
    public string Name
    {
        get
        {
            var settings = _runtimeState.Current;
            var primary = ResolvePrimaryConnection(settings);
            if (primary is not null)
            {
                return $"mailer ({primary.Provider})";
            }

            return _hostTransport is { IsConfigured: true } ? _hostTransport.Name : "none";
        }
    }

    /// <inheritdoc />
    public bool IsConfigured
    {
        get
        {
            var settings = _runtimeState.Current;
            if (ResolvePrimaryConnection(settings) is not null || settings.Connections.Any(static c => c.Enabled))
            {
                return true;
            }

            return _hostTransport?.IsConfigured == true;
        }
    }

    /// <summary>在 <see cref="MailHooks.Sending"/> 阶段应用默认或强制发件人、回复地址策略（零数据库阻塞）。</summary>
    public MailMessage ApplySendingPolicy(MailMessage message) => ApplySendingPolicy(_runtimeState.Current, message);

    /// <summary>按给定配置快照应用默认或强制发件人、回复地址策略（不依赖地址前缀猜测）。</summary>
    public static MailMessage ApplySendingPolicy(MailerSettings settings, MailMessage message)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(message);

        var primary = ResolvePrimaryConnection(settings);
        var sender = message.From;

        if (settings.ForceFromEmail && !string.IsNullOrWhiteSpace(settings.DefaultFromEmail))
        {
            sender = new MailAddress(settings.DefaultFromEmail, sender?.Name);
        }
        else if (sender is null)
        {
            // 未显式指定 From 时：先按全局默认发件邮箱，其次按主通道默认发件邮箱补全；两者皆空则留给宿主默认解析。
            var fallbackAddr = !string.IsNullOrWhiteSpace(settings.DefaultFromEmail)
                ? settings.DefaultFromEmail
                : primary?.FromEmail;
            if (!string.IsNullOrWhiteSpace(fallbackAddr))
            {
                sender = new MailAddress(fallbackAddr, null);
            }
        }

        if (sender is not null)
        {
            if (settings.ForceFromName && !string.IsNullOrWhiteSpace(settings.DefaultFromName))
            {
                sender = sender with { Name = settings.DefaultFromName };
            }
            else if (string.IsNullOrWhiteSpace(sender.Name))
            {
                var fallbackName = !string.IsNullOrWhiteSpace(settings.DefaultFromName)
                    ? settings.DefaultFromName
                    : primary?.FromName;
                if (!string.IsNullOrWhiteSpace(fallbackName))
                {
                    sender = sender with { Name = fallbackName };
                }
            }
        }

        var replyTo = message.ReplyTo;
        if (replyTo is null && !string.IsNullOrWhiteSpace(settings.DefaultReplyTo))
        {
            replyTo = new MailAddress(settings.DefaultReplyTo);
        }

        return message with { From = sender, ReplyTo = replyTo };
    }

    /// <inheritdoc />
    public async Task DeliverAsync(MailMessage message, CancellationToken cancellationToken = default) =>
        _ = await DeliverWithResultAsync(message, cancellationToken);

    /// <inheritdoc />
    public async Task<MailDeliveryResult> DeliverWithResultAsync(MailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        await using var scope = _scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<MailerSettingsStore>();
        var settings = await store.ReadAsync(cancellationToken);

        var target = ResolveConnectionForMessage(settings, message);
        if (target is null)
        {
            if (_hostTransport is { IsConfigured: true })
            {
                var hostMsg = ApplyGlobalForcePolicy(settings, message);
                var hostReceipt = await _hostTransport.DeliverWithResultAsync(hostMsg, cancellationToken);
                return hostReceipt with { EffectiveFrom = hostReceipt.EffectiveFrom ?? hostMsg.From };
            }

            throw new MailDeliveryException(L(_localizer, "尚未配置可用的发信通道。"), "none");
        }

        var fallback = ResolveFallbackConnection(settings, target.Id);
        var primaryMsg = ApplyConnectionFrom(settings, target, message, preferConnectionFrom: false);
        var primaryTag = FormatTransportTag(target);

        try
        {
            var receiptId = await _dispatcher.SendAsync(target, store.ResolveSecret(target), primaryMsg, cancellationToken: cancellationToken);
            return new MailDeliveryResult(primaryTag, receiptId, FallbackUsed: false) { EffectiveFrom = primaryMsg.From };
        }
        catch (Exception primaryEx) when (!(primaryEx is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            // 永久收件人/请求体拒收（如 Postmark 406、HTTP 400/422）不切换备用通道，避免绕过退订抑制或重复无效投递。
            if (fallback is null || primaryEx is MailerProviderException { IsPermanentRecipientError: true })
            {
                throw new MailDeliveryException(primaryEx.Message, primaryTag, primaryEx);
            }

            _logger.LogWarning(
                primaryEx,
                "主发信通道 {PrimaryName}（{PrimaryProvider}）投递失败，自动切换至备用通道 {FallbackName}（{FallbackProvider}）。",
                target.Name,
                target.Provider,
                fallback.Name,
                fallback.Provider);

            var fallbackTag = FormatTransportTag(fallback);
            try
            {
                var fallbackMsg = ApplyConnectionFrom(settings, fallback, message, preferConnectionFrom: true);
                var fallbackReceipt = await _dispatcher.SendAsync(fallback, store.ResolveSecret(fallback), fallbackMsg, cancellationToken: cancellationToken);
                return new MailDeliveryResult(fallbackTag, fallbackReceipt, FallbackUsed: true) { EffectiveFrom = fallbackMsg.From };
            }
            catch (Exception fallbackEx) when (!(fallbackEx is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                throw new MailDeliveryException(
                    L(_localizer, "主通道（{0}）失败：{1}；备用通道（{2}）也失败：{3}", target.Name, primaryEx.Message, fallback.Name, fallbackEx.Message),
                    fallbackTag,
                    fallbackEx);
            }
        }
    }

    /// <summary>后台即时直连发送测试邮件，绕过队列并返回详细诊断结果。</summary>
    public async Task<MailerTestResponse> SendDirectTestAsync(
        MailerTestRequest request,
        ISiteInfo siteInfo,
        MailerSettingsStore store,
        MailerLogService logService,
        IStringLocalizer? localizer = null,
        CancellationToken cancellationToken = default) =>
        (await SendDirectTestWithOutcomeAsync(request, siteInfo, store, logService, localizer, cancellationToken)).Response;

    /// <summary>后台即时直连发送测试邮件，绕过队列并返回诊断结果及是否实际触达发信通道或宿主传输层（未配置连接等本地拒绝不标记长操作）。</summary>
    internal async Task<(MailerTestResponse Response, bool ContactedProvider)> SendDirectTestWithOutcomeAsync(
        MailerTestRequest request,
        ISiteInfo siteInfo,
        MailerSettingsStore store,
        MailerLogService logService,
        IStringLocalizer? localizer = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var toEmail = MailerSettingsStore.ValidateOptionalEmail(request.ToEmail, L(localizer, "Recipient email address is invalid."));
        if (string.IsNullOrEmpty(toEmail))
        {
            throw new InvalidDataException(L(localizer, "Please enter a recipient email address."));
        }

        var settings = await store.ReadAsync(cancellationToken);
        var site = siteInfo.Current;

        MailerConnection? connection = null;
        if (!string.IsNullOrWhiteSpace(request.ConnectionId))
        {
            connection = settings.Connections.FirstOrDefault(c => string.Equals(c.Id, request.ConnectionId, StringComparison.Ordinal))
                ?? throw new KeyNotFoundException(L(localizer, "Mail connection not found."));
        }
        else
        {
            connection = ResolvePrimaryConnection(settings);
        }

        var subject = string.IsNullOrWhiteSpace(request.Subject)
            ? L(localizer, "[{0}] Test Email", site.Name)
            : MailerHeaderPolicy.CleanLine(request.Subject);

        var textBody = L(localizer, "This is a test email from {0} ({1}).\nReceiving this message confirms that your email delivery configuration is working properly.", site.Name, site.Url);
        string? htmlBody = request.IsHtml
            ? $"<div style=\"font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',sans-serif;line-height:1.6;color:#1e1e1e;max-width:560px\">"
              + $"<h2 style=\"margin:0 0 12px;font-size:18px\">{System.Net.WebUtility.HtmlEncode(L(localizer, "{0} Mail Test", site.Name))}</h2>"
              + $"<p>{System.Net.WebUtility.HtmlEncode(L(localizer, "This is a test email from {0}.", site.Name))}</p>"
              + $"<p style=\"color:#555\">{System.Net.WebUtility.HtmlEncode(L(localizer, "Receiving this message confirms that your mail channel is configured correctly and ready to deliver system notifications and password reset emails."))}</p></div>"
            : null;

        // 与常规队列保持一致的发件人解析：先过策略，缺失时依次用通道发件人 → 宿主 MailOptions.FromAddress → noreply@站点域名
        var initialMessage = ApplySendingPolicy(settings, new MailMessage
        {
            To = [new MailAddress(toEmail)],
            From = null,
            Subject = subject,
            TextBody = textBody,
            HtmlBody = htmlBody,
            Kind = "test",
        });

        var resolvedFrom = initialMessage.From ?? ResolveHostOrSiteDefaultFrom(settings, site);
        var baseMessage = ApplyGlobalForcePolicy(settings, initialMessage with { From = resolvedFrom });
        var effectiveMessage = connection is not null
            ? ApplyConnectionFrom(settings, connection, baseMessage, preferConnectionFrom: !settings.ForceFromEmail && string.IsNullOrWhiteSpace(settings.DefaultFromEmail))
            : baseMessage;

        var sw = Stopwatch.StartNew();
        var contacted = false;
        try
        {
            string provider;
            string connName;
            string? receiptId;
            if (connection is not null)
            {
                provider = connection.Provider;
                connName = connection.Name;
                var secret = store.ResolveSecret(connection);
                receiptId = await _dispatcher.SendAsync(connection, secret, effectiveMessage, idempotencyKey: null, onBeforeSend: () => contacted = true, cancellationToken: cancellationToken);
                await logService.RecordDirectTestAsync(settings, effectiveMessage, provider, connName, receiptId, error: null, cancellationToken);
            }
            else if (_hostTransport is { IsConfigured: true })
            {
                contacted = true;
                var hostReceipt = await _hostTransport.DeliverWithResultAsync(effectiveMessage, cancellationToken);
                provider = MailerIds.Providers.Host;
                connName = _hostTransport.Name;
                receiptId = hostReceipt.ProviderMessageId;
                await logService.RecordDirectTestAsync(settings, effectiveMessage, provider, connName, receiptId, error: null, cancellationToken);
            }
            else
            {
                throw new InvalidOperationException(L(localizer, "No mail connection is configured yet. Please add and enable a connection first."));
            }

            sw.Stop();
            return (new MailerTestResponse
            {
                Ok = true,
                Provider = provider,
                ConnectionName = connName,
                ProviderMessageId = receiptId ?? "",
                ElapsedMs = sw.ElapsedMilliseconds,
                Message = L(localizer, "Test email sent."),
            }, contacted);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            sw.Stop();
            var provider = connection?.Provider ?? (_hostTransport is { IsConfigured: true } ? MailerIds.Providers.Host : "none");
            var connName = connection?.Name ?? (_hostTransport?.Name ?? "");
            await logService.RecordDirectTestAsync(settings, effectiveMessage, provider, connName, receiptId: null, error: ex.Message, cancellationToken);
            return (new MailerTestResponse
            {
                Ok = false,
                Provider = provider,
                ConnectionName = connName,
                ElapsedMs = sw.ElapsedMilliseconds,
                Message = L(localizer, "Failed to send test email."),
                Error = ex.Message,
            }, contacted);
        }
    }

    internal static MailerConnection? ResolvePrimaryConnection(MailerSettings settings)
    {
        if (!string.IsNullOrEmpty(settings.PrimaryConnectionId))
        {
            var primary = settings.Connections.FirstOrDefault(c => c.Enabled && string.Equals(c.Id, settings.PrimaryConnectionId, StringComparison.Ordinal));
            if (primary is not null)
            {
                return primary;
            }
        }

        return settings.Connections.FirstOrDefault(static c => c.Enabled);
    }

    internal static MailerConnection? ResolveFallbackConnection(MailerSettings settings, string primaryId)
    {
        if (string.IsNullOrEmpty(settings.FallbackConnectionId) || string.Equals(settings.FallbackConnectionId, primaryId, StringComparison.Ordinal))
        {
            return null;
        }

        return settings.Connections.FirstOrDefault(c => c.Enabled && string.Equals(c.Id, settings.FallbackConnectionId, StringComparison.Ordinal));
    }

    /// <summary>按确定性优先级解析发信通道：精确邮箱匹配 → <c>@domain</c> 域名匹配 → 主通道。</summary>
    internal static MailerConnection? ResolveConnectionForMessage(MailerSettings settings, MailMessage message)
    {
        var fromEmail = message.From?.Address?.Trim();
        if (!string.IsNullOrEmpty(fromEmail))
        {
            // 第一轮：精确邮箱匹配优先
            foreach (var conn in settings.Connections)
            {
                if (!conn.Enabled || string.IsNullOrEmpty(conn.SenderMatch) || conn.SenderMatch.StartsWith('@'))
                {
                    continue;
                }

                if (string.Equals(fromEmail, conn.SenderMatch, StringComparison.OrdinalIgnoreCase))
                {
                    return conn;
                }
            }

            // 第二轮：@domain 域名匹配
            foreach (var conn in settings.Connections)
            {
                if (!conn.Enabled || string.IsNullOrEmpty(conn.SenderMatch) || !conn.SenderMatch.StartsWith('@'))
                {
                    continue;
                }

                if (fromEmail.EndsWith(conn.SenderMatch, StringComparison.OrdinalIgnoreCase))
                {
                    return conn;
                }
            }
        }

        return ResolvePrimaryConnection(settings);
    }

    internal static string FormatTransportTag(MailerConnection connection) => $"{connection.Provider}:{connection.Name}";

    /// <summary>落实通道发件人合成，强制发件邮箱与强制显示名拥有最高优先级（备用通道亦不得覆盖）。</summary>
    internal static MailMessage ApplyConnectionFrom(
        MailerSettings settings,
        MailerConnection connection,
        MailMessage message,
        bool preferConnectionFrom = false)
    {
        var currentFrom = message.From;
        var email = currentFrom?.Address ?? "";
        var name = currentFrom?.Name;

        // 1. 邮箱优先级：强制默认邮箱 > （备用通道优先 / 当前为空时的）通道邮箱 > 当前邮箱
        if (settings.ForceFromEmail && !string.IsNullOrWhiteSpace(settings.DefaultFromEmail))
        {
            email = settings.DefaultFromEmail;
        }
        else if (!string.IsNullOrWhiteSpace(connection.FromEmail) && (preferConnectionFrom || string.IsNullOrWhiteSpace(email)))
        {
            email = connection.FromEmail;
        }

        // 2. 显示名优先级：强制默认显示名 > （备用通道优先 / 当前为空时的）通道显示名 > 当前显示名 > 全局默认显示名
        if (settings.ForceFromName && !string.IsNullOrWhiteSpace(settings.DefaultFromName))
        {
            name = settings.DefaultFromName;
        }
        else if (!string.IsNullOrWhiteSpace(connection.FromName) && (preferConnectionFrom || string.IsNullOrWhiteSpace(name)))
        {
            name = connection.FromName;
        }
        else if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(settings.DefaultFromName))
        {
            name = settings.DefaultFromName;
        }

        return string.IsNullOrWhiteSpace(email)
            ? message
            : message with { From = new MailAddress(email, string.IsNullOrWhiteSpace(name) ? null : name) };
    }

    private static MailMessage ApplyGlobalForcePolicy(MailerSettings settings, MailMessage message)
    {
        var currentFrom = message.From;
        if (currentFrom is null)
        {
            return message;
        }

        var email = settings.ForceFromEmail && !string.IsNullOrWhiteSpace(settings.DefaultFromEmail)
            ? settings.DefaultFromEmail
            : currentFrom.Address;
        var name = settings.ForceFromName && !string.IsNullOrWhiteSpace(settings.DefaultFromName)
            ? settings.DefaultFromName
            : (string.IsNullOrWhiteSpace(currentFrom.Name) && !string.IsNullOrWhiteSpace(settings.DefaultFromName)
                ? settings.DefaultFromName
                : currentFrom.Name);

        return message with { From = new MailAddress(email, string.IsNullOrWhiteSpace(name) ? null : name) };
    }

    private MailAddress ResolveHostOrSiteDefaultFrom(MailerSettings settings, SiteInfo site)
    {
        var name = string.IsNullOrWhiteSpace(settings.DefaultFromName) ? site.Name : settings.DefaultFromName;
        if (!string.IsNullOrWhiteSpace(settings.DefaultFromEmail))
        {
            return new MailAddress(settings.DefaultFromEmail, name);
        }

        if (_hostTransport?.DefaultFrom is { } hostFrom)
        {
            return string.IsNullOrWhiteSpace(hostFrom.Name) ? hostFrom with { Name = name } : hostFrom;
        }

        var host = Uri.TryCreate(site.Url, UriKind.Absolute, out var uri) && uri.HostNameType == UriHostNameType.Dns && !string.IsNullOrWhiteSpace(uri.IdnHost)
            ? uri.IdnHost
            : "localhost";
        return new MailAddress("noreply@" + host, name);
    }

    private static string L(IStringLocalizer? localizer, string key, params object[] args)
    {
        if (localizer is not null)
        {
            return args.Length == 0 ? localizer[key].Value : localizer[key, args].Value;
        }

        return args.Length == 0 ? key : string.Format(System.Globalization.CultureInfo.InvariantCulture, key, args);
    }
}
