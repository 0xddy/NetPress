using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Data;
using NetPress.Jobs;
using NetPress.Mail;
using NetPress.Plugins.Mailer.Data;
using NetPress.Plugins.Mailer.Providers;

namespace NetPress.Plugins.Mailer;

/// <summary>邮件日志记录服务：监听入队、投递成功、投递失败与即时测试，保护敏感账户邮件正文并支持安全重发。</summary>
public sealed class MailerLogService
{
    private const int MaxSubjectLength = 512;
    private const int MaxTextBodyLength = 200_000;
    private const int MaxHtmlBodyLength = 400_000;

    private readonly MailerDbContext _db;
    private readonly IPluginDatabase _database;
    private readonly MailerRuntimeState _runtimeState;
    private readonly TimeProvider _clock;
    private readonly ILogger<MailerLogService> _logger;

    public MailerLogService(
        MailerDbContext db,
        IPluginDatabase database,
        MailerRuntimeState runtimeState,
        TimeProvider clock,
        ILogger<MailerLogService> logger)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(runtimeState);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _database = database;
        _runtimeState = runtimeState;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>判断是否为包含一次性账户凭据/设密链接的敏感邮件（强制不保存正文且禁止从日志重发）。</summary>
    public static bool IsSensitiveKind(string? kind) =>
        string.Equals(kind, "password-reset", StringComparison.OrdinalIgnoreCase)
        || string.Equals(kind, "new-user", StringComparison.OrdinalIgnoreCase);

    /// <summary>判断某条日志是否允许重发。</summary>
    public static bool CanResendRow(string? kind, string? status, bool hasBody, bool truncated) =>
        hasBody
        && !truncated
        && !IsSensitiveKind(kind)
        && !string.Equals(status, MailerIds.LogStatuses.Queued, StringComparison.Ordinal)
        && !string.Equals(status, MailerIds.LogStatuses.Retrying, StringComparison.Ordinal);

    /// <summary>记录邮件入队状态（幂等：若快工作者已先写入终态或重试记录则不降级）。</summary>
    public async Task OnQueuedAsync(MailQueued args, CancellationToken cancellationToken)
    {
        var settings = _runtimeState.Current;
        if (!settings.EnableLogging)
        {
            return;
        }

        // 若任务工作者已抢先写入同 JobId 的 Sent/Failed/Retrying 记录，晚到的 Queued 事件绝不重复插行或降级状态。
        var exists = await _db.Logs.AsNoTracking().AnyAsync(r => r.JobId == args.JobId, cancellationToken);
        if (exists)
        {
            return;
        }

        var resolved = MailerTransport.ResolveConnectionForMessage(settings, args.Message);
        var row = BuildRow(
            args.Message,
            jobId: args.JobId,
            status: MailerIds.LogStatuses.Queued,
            provider: resolved?.Provider ?? MailerIds.Providers.Host,
            connectionName: resolved?.Name ?? "",
            storeBody: settings.StoreBodyInLogs);

        _db.Logs.Add(row);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (_database.IsUniqueViolation(ex))
        {
            // 唯一索引（ix_netpress_mailer_logs_job）兜底并发写入：工作者已先写入终态行，放弃本次排队插入。
            _db.Entry(row).State = EntityState.Detached;
        }
    }

    /// <summary>记录邮件投递成功（同步刷新实际投递发件人与回执 ID）。</summary>
    public async Task OnSentAsync(MailSent args, CancellationToken cancellationToken)
    {
        var settings = _runtimeState.Current;
        if (!settings.EnableLogging)
        {
            return;
        }

        var (provider, connName) = ParseTransportTag(args.Transport);
        var now = _clock.GetUtcNow().UtcDateTime;
        var row = args.JobId is { } jobId
            ? await _db.Logs.FirstOrDefaultAsync(r => r.JobId == jobId, cancellationToken)
            : null;

        if (row is null)
        {
            row = BuildRow(args.Message, args.JobId, MailerIds.LogStatuses.Sent, provider, connName, settings.StoreBodyInLogs);
            row.Attempts = 1;
            row.SentAt = now;
            row.FallbackUsed = args.FallbackUsed;
            row.ProviderMessageId = Truncate(args.ProviderMessageId ?? "", 256);
            _db.Logs.Add(row);
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException ex) when (args.JobId is { } raceJobId && _database.IsUniqueViolation(ex))
            {
                // 与 OnQueuedAsync 并发冲突：分离新建实体，重新加载已存在行并更新为终态。
                _db.Entry(row).State = EntityState.Detached;
                row = await _db.Logs.FirstOrDefaultAsync(r => r.JobId == raceJobId, cancellationToken);
                if (row is null)
                {
                    throw;
                }
            }
        }

        ApplySentUpdate(row, args, provider, connName, now);
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>记录邮件投递失败（区分重试中与最终失败，记录实际尝试的通道标识）。</summary>
    public async Task OnFailedAsync(MailFailed args, CancellationToken cancellationToken)
    {
        var settings = _runtimeState.Current;
        if (!settings.EnableLogging)
        {
            return;
        }

        var (provider, connName) = ParseTransportTag(args.Transport ?? "");
        var status = args.Final ? MailerIds.LogStatuses.Failed : MailerIds.LogStatuses.Retrying;
        var row = args.JobId is { } jobId
            ? await _db.Logs.FirstOrDefaultAsync(r => r.JobId == jobId, cancellationToken)
            : null;

        if (row is null)
        {
            row = BuildRow(args.Message, args.JobId, status, provider, connName, settings.StoreBodyInLogs);
            row.Attempts = Math.Max(1, args.Attempt);
            row.ErrorMessage = Truncate(args.Error, 1000);
            _db.Logs.Add(row);
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException ex) when (args.JobId is { } raceJobId && _database.IsUniqueViolation(ex))
            {
                _db.Entry(row).State = EntityState.Detached;
                row = await _db.Logs.FirstOrDefaultAsync(r => r.JobId == raceJobId, cancellationToken);
                if (row is null)
                {
                    throw;
                }
            }
        }

        ApplyFailedUpdate(row, args, status, provider, connName);
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>记录后台即时测试发信日志。</summary>
    public async Task RecordDirectTestAsync(
        MailerSettings settings,
        MailMessage message,
        string provider,
        string connectionName,
        string? receiptId,
        string? error,
        CancellationToken cancellationToken)
    {
        if (!settings.EnableLogging)
        {
            return;
        }

        try
        {
            var ok = string.IsNullOrEmpty(error);
            var row = BuildRow(
                message,
                jobId: null,
                status: ok ? MailerIds.LogStatuses.TestSent : MailerIds.LogStatuses.TestFailed,
                provider: provider,
                connectionName: connectionName,
                storeBody: settings.StoreBodyInLogs);
            row.Attempts = 1;
            row.SentAt = ok ? _clock.GetUtcNow().UtcDateTime : null;
            row.ProviderMessageId = Truncate(receiptId ?? "", 256);
            row.ErrorMessage = Truncate(error ?? "", 1000);
            _db.Logs.Add(row);
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "写入测试邮件日志失败。");
        }
    }

    /// <summary>从日志条目恢复完整 <see cref="MailMessage"/> 用于一键重发；敏感邮件、正文被截断或进行中任务返回 <see langword="null"/>。</summary>
    public static MailMessage? RestoreMessage(MailerLogRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (IsSensitiveKind(row.Kind) || (row.TextBody is null && row.HtmlBody is null))
        {
            return null;
        }

        if (row.Status is MailerIds.LogStatuses.Queued or MailerIds.LogStatuses.Retrying)
        {
            return null;
        }

        var snapshot = ParseRecipients(row.RecipientsJson);
        if (snapshot.Truncated)
        {
            return null;
        }

        var to = snapshot.To.Where(static a => !string.IsNullOrWhiteSpace(a.Address))
            .Select(static a => new MailAddress(a.Address, a.Name))
            .ToList();
        if (to.Count == 0 && !string.IsNullOrWhiteSpace(row.ToSummary))
        {
            foreach (var part in row.ToSummary.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Contains('@', StringComparison.Ordinal))
                {
                    to.Add(new MailAddress(part));
                }
            }
        }

        if (to.Count == 0)
        {
            return null;
        }

        var cc = snapshot.Cc.Where(static a => !string.IsNullOrWhiteSpace(a.Address))
            .Select(static a => new MailAddress(a.Address, a.Name))
            .ToList();
        var bcc = snapshot.Bcc.Where(static a => !string.IsNullOrWhiteSpace(a.Address))
            .Select(static a => new MailAddress(a.Address, a.Name))
            .ToList();

        Dictionary<string, string>? headers = null;
        if (snapshot.Headers is { Count: > 0 })
        {
            headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in MailerHeaderPolicy.Filter(snapshot.Headers))
            {
                headers[k] = v;
            }
        }

        return new MailMessage
        {
            To = to,
            Cc = cc.Count > 0 ? cc : null,
            Bcc = bcc.Count > 0 ? bcc : null,
            From = string.IsNullOrWhiteSpace(row.FromAddress) ? null : new MailAddress(row.FromAddress, string.IsNullOrWhiteSpace(row.FromName) ? null : row.FromName),
            ReplyTo = string.IsNullOrWhiteSpace(row.ReplyToAddress) ? null : new MailAddress(row.ReplyToAddress, string.IsNullOrWhiteSpace(snapshot.ReplyToName) ? null : snapshot.ReplyToName),
            Subject = row.Subject,
            TextBody = row.TextBody ?? "",
            HtmlBody = row.HtmlBody,
            Kind = string.IsNullOrWhiteSpace(row.Kind) ? "resend" : row.Kind,
            Headers = headers is { Count: > 0 } ? headers : null,
        };
    }

    public static MailerLogListItem ToListItem(MailerLogRow r)
    {
        var sensitive = IsSensitiveKind(r.Kind);
        var hasBody = !sensitive && (r.TextBody is not null || r.HtmlBody is not null);
        var snapshot = ParseRecipients(r.RecipientsJson);
        return new MailerLogListItem
        {
            Id = r.Id,
            JobId = r.JobId,
            OccurredAt = new DateTimeOffset(DateTime.SpecifyKind(r.OccurredAt, DateTimeKind.Utc)),
            SentAt = r.SentAt is { } s ? new DateTimeOffset(DateTime.SpecifyKind(s, DateTimeKind.Utc)) : null,
            Status = r.Status,
            Kind = r.Kind,
            Provider = r.Provider,
            ConnectionName = r.ConnectionName,
            FromAddress = r.FromAddress,
            FromName = r.FromName,
            ToSummary = r.ToSummary,
            Subject = r.Subject,
            Attempts = r.Attempts,
            FallbackUsed = r.FallbackUsed,
            HasBody = hasBody,
            CanResend = CanResendRow(r.Kind, r.Status, hasBody, snapshot.Truncated),
            ProviderMessageId = r.ProviderMessageId,
            ErrorMessage = r.ErrorMessage,
        };
    }

    public static MailerRecipientsSnapshot ParseRecipients(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new MailerRecipientsSnapshot();
        }

        try
        {
            return JsonSerializer.Deserialize(json, MailerJson.Default.MailerRecipientsSnapshot) ?? new MailerRecipientsSnapshot();
        }
        catch (JsonException)
        {
            return new MailerRecipientsSnapshot();
        }
    }

    private static void ApplySentUpdate(MailerLogRow row, MailSent args, string provider, string connName, DateTime now)
    {
        row.Status = MailerIds.LogStatuses.Sent;
        row.Provider = Truncate(provider, 32);
        row.ConnectionName = Truncate(connName, 128);
        if (args.Message.From is { } deliveredFrom)
        {
            row.FromAddress = Truncate(deliveredFrom.Address, 254);
            row.FromName = Truncate(deliveredFrom.Name ?? "", 128);
        }

        row.SentAt = now;
        row.Attempts = Math.Max(1, row.Attempts + 1);
        row.FallbackUsed = args.FallbackUsed;
        row.ProviderMessageId = Truncate(args.ProviderMessageId ?? "", 256);
        row.ErrorMessage = "";
    }

    private static void ApplyFailedUpdate(MailerLogRow row, MailFailed args, string status, string provider, string connName)
    {
        row.Status = status;
        if (!string.IsNullOrEmpty(provider))
        {
            row.Provider = Truncate(provider, 32);
        }

        if (!string.IsNullOrEmpty(connName))
        {
            row.ConnectionName = Truncate(connName, 128);
        }

        row.Attempts = Math.Max(row.Attempts, args.Attempt);
        row.ErrorMessage = Truncate(args.Error, 1000);
    }

    private MailerLogRow BuildRow(MailMessage message, long? jobId, string status, string provider, string connectionName, bool storeBody)
    {
        var sensitive = IsSensitiveKind(message.Kind);
        var shouldStoreBody = storeBody && !sensitive;
        var subjectTruncated = message.Subject.Length > MaxSubjectLength;
        var textTruncated = shouldStoreBody && message.TextBody.Length > MaxTextBodyLength;
        var htmlTruncated = shouldStoreBody && message.HtmlBody is not null && message.HtmlBody.Length > MaxHtmlBodyLength;

        Dictionary<string, string>? safeHeaders = null;
        if (!sensitive && message.Headers is { Count: > 0 })
        {
            safeHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in MailerHeaderPolicy.Filter(message.Headers))
            {
                safeHeaders[k] = v;
            }
        }

        var recipients = new MailerRecipientsSnapshot
        {
            To = message.To.Select(static a => new MailerAddressItem { Address = a.Address, Name = a.Name }).ToList(),
            Cc = message.Cc?.Select(static a => new MailerAddressItem { Address = a.Address, Name = a.Name }).ToList() ?? [],
            Bcc = message.Bcc?.Select(static a => new MailerAddressItem { Address = a.Address, Name = a.Name }).ToList() ?? [],
            ReplyToName = string.IsNullOrWhiteSpace(message.ReplyTo?.Name) ? null : message.ReplyTo.Name,
            Headers = safeHeaders is { Count: > 0 } ? safeHeaders : null,
            Truncated = subjectTruncated || textTruncated || htmlTruncated,
        };

        return new MailerLogRow
        {
            JobId = jobId,
            OccurredAt = _clock.GetUtcNow().UtcDateTime,
            Status = Truncate(status, 20),
            Kind = Truncate(message.Kind ?? "", 64),
            Provider = Truncate(provider, 32),
            ConnectionName = Truncate(connectionName, 128),
            FromAddress = Truncate(message.From?.Address ?? "", 254),
            FromName = Truncate(message.From?.Name ?? "", 128),
            ToSummary = Truncate(string.Join(", ", message.To.Select(static a => a.Address)), 512),
            RecipientsJson = JsonSerializer.Serialize(recipients, MailerJson.Default.MailerRecipientsSnapshot),
            ReplyToAddress = Truncate(message.ReplyTo?.Address ?? "", 254),
            Subject = Truncate(message.Subject, MaxSubjectLength),
            TextBody = shouldStoreBody ? TruncateNullable(message.TextBody, MaxTextBodyLength) : null,
            HtmlBody = shouldStoreBody ? TruncateNullable(message.HtmlBody, MaxHtmlBodyLength) : null,
            Attempts = 0,
            FallbackUsed = false,
            ProviderMessageId = "",
            ErrorMessage = "",
        };
    }

    internal static (string Provider, string ConnectionName) ParseTransportTag(string transport)
    {
        if (string.IsNullOrWhiteSpace(transport))
        {
            return ("", "");
        }

        var colon = transport.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0)
        {
            return (transport[..colon], transport[(colon + 1)..]);
        }

        if (transport is "smtp" or "pickup" or "none")
        {
            return (MailerIds.Providers.Host, transport);
        }

        return (transport, "");
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static string? TruncateNullable(string? value, int maxLength) =>
        value is null ? null : (value.Length <= maxLength ? value : value[..maxLength]);
}

/// <summary>每日清理超过保留天数的过期邮件日志。</summary>
public sealed class MailerCleanupJob(
    MailerSettingsStore settingsStore,
    MailerDbContext db,
    IDistributedLock locks,
    TimeProvider clock,
    ILogger<MailerCleanupJob> logger) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        await using var lease = await locks.AcquireAsync(MailerIds.CleanupLock, ct);

        var settings = await settingsStore.ReadAsync(ct);
        if (settings.LogRetentionDays <= 0)
        {
            return;
        }

        var cutoff = clock.GetUtcNow().AddDays(-settings.LogRetentionDays).UtcDateTime;
        var deleted = await db.Logs.Where(r => r.OccurredAt < cutoff).ExecuteDeleteAsync(ct);
        if (deleted > 0 && logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("邮件日志定期清理完成：删除 {Count} 条超过 {Days} 天的记录。", deleted, settings.LogRetentionDays);
        }
    }
}
