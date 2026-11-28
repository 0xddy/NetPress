using System.Text.Json.Serialization;

namespace NetPress.Plugins.Mailer;

/// <summary>单条发信通道持久化配置（敏感密钥经 Data Protection 加密保存）。</summary>
public sealed class MailerConnection
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Provider { get; set; } = MailerIds.Providers.Smtp;
    public bool Enabled { get; set; } = true;
    public string FromEmail { get; set; } = "";
    public string FromName { get; set; } = "";

    /// <summary>可选发件路由匹配（完整邮箱如 <c>support@example.com</c> 或域名如 <c>@alerts.example.com</c>）。</summary>
    public string SenderMatch { get; set; } = "";

    // SMTP 字段
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 587;
    public string SmtpSecurity { get; set; } = MailerIds.SmtpSecurity.Auto;
    public bool SmtpAuth { get; set; } = true;
    public string SmtpUserName { get; set; } = "";

    // HTTP 服务商扩展字段
    /// <summary>Mailgun 域或阿里云 AccessKeyId 等非密标识。</summary>
    public string ApiDomain { get; set; } = "";

    /// <summary>区域：Mailgun（us / eu）、阿里云 DirectMail（cn-hangzhou / ap-southeast-1 / ap-southeast-2）。</summary>
    public string ApiRegion { get; set; } = "";

    /// <summary>阿里云 AccessKeyId 或 Postmark MessageStream 等非密账号参数。</summary>
    public string ApiAccountId { get; set; } = "";

    /// <summary>加密后的主密钥（SMTP 密码 / Resend·Postmark·Brevo·SendGrid·Mailgun API Key / 阿里云 AccessKeySecret）。</summary>
    public string? ProtectedSecret { get; set; }

    /// <summary>连接与发送超时（秒）。</summary>
    public int TimeoutSeconds { get; set; } = 20;
}

/// <summary>邮件插件完整配置。</summary>
public sealed class MailerSettings
{
    public long Version { get; set; } = 1;
    public List<MailerConnection> Connections { get; set; } = [];
    public string PrimaryConnectionId { get; set; } = "";
    public string FallbackConnectionId { get; set; } = "";

    public string DefaultFromEmail { get; set; } = "";
    public string DefaultFromName { get; set; } = "";
    public bool ForceFromEmail { get; set; }
    public bool ForceFromName { get; set; }
    public string DefaultReplyTo { get; set; } = "";

    public bool EnableLogging { get; set; } = true;
    public bool StoreBodyInLogs { get; set; } = true;
    public int LogRetentionDays { get; set; } = 30;
}

/// <summary>后台只读连接视图（绝不返回明文密钥）。</summary>
public sealed class MailerConnectionView
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Provider { get; set; } = "";
    public bool Enabled { get; set; }
    public bool IsPrimary { get; set; }
    public bool IsFallback { get; set; }
    public string FromEmail { get; set; } = "";
    public string FromName { get; set; } = "";
    public string SenderMatch { get; set; } = "";
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; }
    public string SmtpSecurity { get; set; } = "";
    public bool SmtpAuth { get; set; }
    public string SmtpUserName { get; set; } = "";
    public string ApiDomain { get; set; } = "";
    public string ApiRegion { get; set; } = "";
    public string ApiAccountId { get; set; } = "";
    public bool HasSecret { get; set; }
    public bool HasDeploymentSecret { get; set; }
    public int TimeoutSeconds { get; set; }
}

/// <summary>后台完整设置视图。</summary>
public sealed class MailerSettingsView
{
    public long Version { get; set; }
    public bool CanManage { get; set; }
    public bool HostTransportConfigured { get; set; }
    public string HostTransportName { get; set; } = "none";
    public string ActiveTransportName { get; set; } = "none";
    public string PrimaryConnectionId { get; set; } = "";
    public string FallbackConnectionId { get; set; } = "";
    public string DefaultFromEmail { get; set; } = "";
    public string DefaultFromName { get; set; } = "";
    public bool ForceFromEmail { get; set; }
    public bool ForceFromName { get; set; }
    public string DefaultReplyTo { get; set; } = "";
    public bool EnableLogging { get; set; }
    public bool StoreBodyInLogs { get; set; }
    public int LogRetentionDays { get; set; }
    public List<MailerConnectionView> Connections { get; set; } = [];
}

/// <summary>更新全局邮件设置的请求。</summary>
public sealed class MailerSettingsUpdateRequest
{
    public long Version { get; set; }
    public string? PrimaryConnectionId { get; set; }
    public string? FallbackConnectionId { get; set; }
    public string? DefaultFromEmail { get; set; }
    public string? DefaultFromName { get; set; }
    public bool? ForceFromEmail { get; set; }
    public bool? ForceFromName { get; set; }
    public string? DefaultReplyTo { get; set; }
    public bool? EnableLogging { get; set; }
    public bool? StoreBodyInLogs { get; set; }
    public int? LogRetentionDays { get; set; }
}

/// <summary>新建或编辑发信通道的请求。</summary>
public sealed class MailerConnectionUpsertRequest
{
    public long? ExpectedVersion { get; set; }
    public string Name { get; set; } = "";
    public string Provider { get; set; } = MailerIds.Providers.Smtp;
    public bool Enabled { get; set; } = true;
    public bool SetAsPrimary { get; set; }
    public bool SetAsFallback { get; set; }
    public string? FromEmail { get; set; }
    public string? FromName { get; set; }
    public string? SenderMatch { get; set; }
    public string? SmtpHost { get; set; }
    public int? SmtpPort { get; set; }
    public string? SmtpSecurity { get; set; }
    public bool? SmtpAuth { get; set; }
    public string? SmtpUserName { get; set; }
    public string? ApiDomain { get; set; }
    public string? ApiRegion { get; set; }
    public string? ApiAccountId { get; set; }
    public string? Secret { get; set; }
    public bool ClearSecret { get; set; }
    public int? TimeoutSeconds { get; set; }
}

/// <summary>概览统计响应。</summary>
public sealed class MailerOverviewResponse
{
    public bool IsConfigured { get; set; }
    public string ActiveTransportName { get; set; } = "none";
    public string PrimaryConnectionName { get; set; } = "";
    public string PrimaryProvider { get; set; } = "";
    public string FallbackConnectionName { get; set; } = "";
    public string FallbackProvider { get; set; } = "";
    public int ConnectionsCount { get; set; }
    public int SentLast30Days { get; set; }
    public int FailedLast30Days { get; set; }
    public int SentLast7Days { get; set; }
    public int SentToday { get; set; }
    public int FallbackDeliveries30Days { get; set; }
    public int QueuedCount { get; set; }
    public Dictionary<string, int> ByProvider30Days { get; set; } = new(StringComparer.Ordinal);
    public List<MailerLogListItem> RecentFailures { get; set; } = [];
}

/// <summary>收件地址快照（序列化到日志用于重发）。</summary>
public sealed class MailerAddressItem
{
    public string Address { get; set; } = "";
    public string? Name { get; set; }
}

/// <summary>完整收件人及重发元数据快照。</summary>
public sealed class MailerRecipientsSnapshot
{
    public List<MailerAddressItem> To { get; set; } = [];
    public List<MailerAddressItem> Cc { get; set; } = [];
    public List<MailerAddressItem> Bcc { get; set; } = [];
    public string? ReplyToName { get; set; }
    public Dictionary<string, string>? Headers { get; set; }
    public bool Truncated { get; set; }
}

/// <summary>邮件日志列表项。</summary>
public sealed class MailerLogListItem
{
    public long Id { get; set; }
    public long? JobId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public string Status { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Provider { get; set; } = "";
    public string ConnectionName { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "";
    public string ToSummary { get; set; } = "";
    public string Subject { get; set; } = "";
    public int Attempts { get; set; }
    public bool FallbackUsed { get; set; }
    public bool HasBody { get; set; }
    public bool CanResend { get; set; }
    public string ProviderMessageId { get; set; } = "";
    public string ErrorMessage { get; set; } = "";
}

/// <summary>邮件日志详情（含正文与完整收件人）。</summary>
public sealed class MailerLogDetailResponse
{
    public MailerLogListItem Meta { get; set; } = new();
    public string ReplyToAddress { get; set; } = "";
    public MailerRecipientsSnapshot Recipients { get; set; } = new();
    public string? TextBody { get; set; }
    public string? HtmlBody { get; set; }
}

/// <summary>分页邮件日志响应。</summary>
public sealed class MailerLogPageResponse
{
    public List<MailerLogListItem> Items { get; set; } = [];
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int Total { get; set; }
}

/// <summary>即时测试发信请求。</summary>
public sealed class MailerTestRequest
{
    public string ToEmail { get; set; } = "";
    public string? ConnectionId { get; set; }
    public bool IsHtml { get; set; } = true;
    public string? Subject { get; set; }
}

/// <summary>即时测试发信结果。</summary>
public sealed class MailerTestResponse
{
    public bool Ok { get; set; }
    public string Provider { get; set; } = "";
    public string ConnectionName { get; set; } = "";
    public string ProviderMessageId { get; set; } = "";
    public bool FallbackUsed { get; set; }
    public long ElapsedMs { get; set; }
    public string Message { get; set; } = "";
    public string Error { get; set; } = "";
}

/// <summary>通用状态消息。</summary>
public sealed class MailerStatusMessage
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public long? JobId { get; set; }
}

/// <summary>邮件插件源生成 JSON 上下文。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MailerSettings))]
[JsonSerializable(typeof(MailerSettingsView))]
[JsonSerializable(typeof(MailerSettingsUpdateRequest))]
[JsonSerializable(typeof(MailerConnectionUpsertRequest))]
[JsonSerializable(typeof(MailerOverviewResponse))]
[JsonSerializable(typeof(MailerRecipientsSnapshot))]
[JsonSerializable(typeof(MailerLogListItem))]
[JsonSerializable(typeof(MailerLogDetailResponse))]
[JsonSerializable(typeof(MailerLogPageResponse))]
[JsonSerializable(typeof(MailerTestRequest))]
[JsonSerializable(typeof(MailerTestResponse))]
[JsonSerializable(typeof(MailerStatusMessage))]
internal sealed partial class MailerJson : JsonSerializerContext;
