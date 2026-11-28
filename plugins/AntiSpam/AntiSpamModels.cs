using System.Text.Json.Serialization;

namespace NetPress.Plugins.AntiSpam;

/// <summary>反垃圾插件持久化配置（存入 <c>ISettingStore</c>）。</summary>
internal sealed class AntiSpamSettings
{
    public long Version { get; set; } = 1;
    public string Mode { get; set; } = AntiSpamIds.Modes.LocalOnly;
    public string Preset { get; set; } = AntiSpamIds.Presets.Balanced;

    public int SuspectThreshold { get; set; } = 30;
    public int SpamThreshold { get; set; } = 55;
    public int DiscardThreshold { get; set; } = 82;
    public bool DiscardHighConfidence { get; set; }

    public bool EnableLinks { get; set; } = true;
    public bool EnableObfuscation { get; set; } = true;
    public bool EnableSemantics { get; set; } = true;
    public bool EnableMetadata { get; set; } = true;
    public bool EnableBehavior { get; set; } = true;
    public bool EnableScriptMismatch { get; set; }

    public bool HybridCheckSuspectOnly { get; set; }
    public string AkismetFallback { get; set; } = AntiSpamIds.Fallbacks.HoldPending;
    public bool AkismetTestMode { get; set; }
    public bool SkipCloudOnPrivateContent { get; set; } = true;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProtectedAkismetApiKey { get; set; }

    public string AkismetKeyStatus { get; set; } = "unconfigured";
    public DateTimeOffset? AkismetVerifiedAt { get; set; }

    public int SpamRetentionDays { get; set; } = 15;
    public int LogRetentionDays { get; set; } = 90;

    public string[] AllowIps { get; set; } = [];
    public string[] AllowEmails { get; set; } = [];
    public string[] BlockIps { get; set; } = [];
    public string[] BlockEmails { get; set; } = [];
    public string[] BlockDomains { get; set; } = [];
    public string[] CustomSpamPhrases { get; set; } = [];
    public string[] CustomDisposableDomains { get; set; } = [];

    /// <summary>扫描任务最新状态摘要。</summary>
    public AntiSpamScanState Scan { get; set; } = new();
}

/// <summary>存量待审扫描进度摘要。</summary>
internal sealed class AntiSpamScanState
{
    public string Status { get; set; } = "idle";
    public long LastCursorId { get; set; }
    public int Checked { get; set; }
    public int MarkedSpam { get; set; }
    public int Skipped { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? LastError { get; set; }
}

/// <summary>单条命中评分信号（可解释明细）。</summary>
internal sealed class AntiSpamSignal
{
    public string Code { get; set; } = "";
    public string Dimension { get; set; } = "";
    public int Delta { get; set; }
    public string Detail { get; set; } = "";
}

/// <summary>各维度得分小计。</summary>
internal sealed class AntiSpamDimensionScore
{
    public string Dimension { get; set; } = "";
    public int Raw { get; set; }
    public int Capped { get; set; }
    public int Cap { get; set; }
}

/// <summary>供后台 Akismet 反馈复用的原请求快照。</summary>
internal sealed class AntiSpamRequestSnapshot
{
    public string Blog { get; set; } = "";
    public string? Permalink { get; set; }
    public string CommentType { get; set; } = "comment";
    public string? UserIp { get; set; }
    public string? UserAgent { get; set; }
    public string? Referrer { get; set; }
    public string AuthorName { get; set; } = "";
    public string? AuthorEmail { get; set; }
    public string? AuthorUrl { get; set; }
    public string Content { get; set; } = "";
    public DateTimeOffset? CommentDateUtc { get; set; }
    public DateTimeOffset? PostModifiedUtc { get; set; }
    public string? BlogLang { get; set; }
    public bool AkismetEvaluated { get; set; }
    public bool? AkismetIsSpam { get; set; }
    public string[] ReputationTargets { get; set; } = [];
    public double ReputationSpamApplied { get; set; }
    public DateTimeOffset? ReputationAppliedAt { get; set; }
}

/// <summary>本地评分或总控评估结果。</summary>
internal sealed class AntiSpamDecision
{
    public string Verdict { get; set; } = AntiSpamIds.Verdicts.Ham;
    public string Engine { get; set; } = AntiSpamIds.Engines.Local;
    public int Score { get; set; }
    public int PositiveDimensionsHit { get; set; }
    public bool StrongMultiEvidence { get; set; }
    public bool DiscardRecommended { get; set; }
    public int? RecheckAfterSeconds { get; set; }
    public string? AkismetGuid { get; set; }
    public bool AkismetEvaluated { get; set; }
    public bool? AkismetIsSpam { get; set; }
    public bool AkismetFailed { get; set; }
    public string? AkismetError { get; set; }
    public List<AntiSpamSignal> Signals { get; set; } = [];
    public List<AntiSpamDimensionScore> Dimensions { get; set; } = [];
    public string BodyHash { get; set; } = "";
    public string IpHash { get; set; } = "";
    public string AuthorKeyHash { get; set; } = "";
    public string EmailDomain { get; set; } = "";
    public string PrimaryUrlDomain { get; set; } = "";
    public string[] ExternalDomains { get; set; } = [];
    public AntiSpamRequestSnapshot Snapshot { get; set; } = new();
}

/// <summary>Akismet 异步纠偏与本地信誉学习任务负载。</summary>
internal sealed class AntiSpamFeedbackPayload
{
    public long CommentId { get; set; }
    public int ExpectedVersion { get; set; }
    public string ExpectedStatus { get; set; } = "";
    public string TargetLabel { get; set; } = "";
}

/// <summary>Akismet 延时复查任务负载。</summary>
internal sealed class AntiSpamRecheckPayload
{
    public long CommentId { get; set; }
    public int ExpectedVersion { get; set; }
    public string OperationKey { get; set; } = "";
}

/// <summary>存量待审队列扫描任务负载。</summary>
internal sealed class AntiSpamScanPayload
{
    public long AfterId { get; set; }
    public string BatchId { get; set; } = "";
}

/// <summary>后台概览统计 DTO。</summary>
internal sealed class AntiSpamOverviewResponse
{
    public string Mode { get; set; } = "";
    public string Preset { get; set; } = "";
    public bool HasAkismetKey { get; set; }
    public string AkismetKeyStatus { get; set; } = "";
    public DateTimeOffset? AkismetVerifiedAt { get; set; }
    public int TotalLast7Days { get; set; }
    public int BlockedLast7Days { get; set; }
    public int TotalLast30Days { get; set; }
    public int BlockedLast30Days { get; set; }
    public int SuspectLast30Days { get; set; }
    public int DiscardedLast30Days { get; set; }
    public int BlockedToday { get; set; }
    public int FalsePositivesLast30Days { get; set; }
    public int MissedSpamLast30Days { get; set; }
    public int PendingCommentsCount { get; set; }
    public int SpamCommentsCount { get; set; }
    public Dictionary<string, int> ByEngine30Days { get; set; } = new(StringComparer.Ordinal);
    public AntiSpamScanState Scan { get; set; } = new();
}

/// <summary>后台设置只读视图 DTO（永不返回明文 Akismet Key）。</summary>
internal sealed class AntiSpamSettingsView
{
    public long Version { get; set; }
    public string Mode { get; set; } = "";
    public string Preset { get; set; } = "";
    public int SuspectThreshold { get; set; }
    public int SpamThreshold { get; set; }
    public int DiscardThreshold { get; set; }
    public bool DiscardHighConfidence { get; set; }
    public bool EnableLinks { get; set; }
    public bool EnableObfuscation { get; set; }
    public bool EnableSemantics { get; set; }
    public bool EnableMetadata { get; set; }
    public bool EnableBehavior { get; set; }
    public bool EnableScriptMismatch { get; set; }
    public bool HybridCheckSuspectOnly { get; set; }
    public string AkismetFallback { get; set; } = "";
    public bool AkismetTestMode { get; set; }
    public bool SkipCloudOnPrivateContent { get; set; }
    public bool HasAkismetKey { get; set; }
    public bool HasDeploymentAkismetKey { get; set; }
    public string AkismetKeyStatus { get; set; } = "";
    public DateTimeOffset? AkismetVerifiedAt { get; set; }
    public int SpamRetentionDays { get; set; }
    public int LogRetentionDays { get; set; }
    public string[] AllowIps { get; set; } = [];
    public string[] AllowEmails { get; set; } = [];
    public string[] BlockIps { get; set; } = [];
    public string[] BlockEmails { get; set; } = [];
    public string[] BlockDomains { get; set; } = [];
    public string[] CustomSpamPhrases { get; set; } = [];
    public string[] CustomDisposableDomains { get; set; } = [];
    public bool CanManage { get; set; }
    public bool CanModerateComments { get; set; }
}

/// <summary>后台保存设置请求 DTO。</summary>
internal sealed class AntiSpamSettingsUpdateRequest
{
    public long Version { get; set; }
    public string? Mode { get; set; }
    public string? Preset { get; set; }
    public int? SuspectThreshold { get; set; }
    public int? SpamThreshold { get; set; }
    public int? DiscardThreshold { get; set; }
    public bool? DiscardHighConfidence { get; set; }
    public bool? EnableLinks { get; set; }
    public bool? EnableObfuscation { get; set; }
    public bool? EnableSemantics { get; set; }
    public bool? EnableMetadata { get; set; }
    public bool? EnableBehavior { get; set; }
    public bool? EnableScriptMismatch { get; set; }
    public bool? HybridCheckSuspectOnly { get; set; }
    public string? AkismetFallback { get; set; }
    public bool? AkismetTestMode { get; set; }
    public bool? SkipCloudOnPrivateContent { get; set; }
    public string? AkismetApiKey { get; set; }
    public bool ClearAkismetApiKey { get; set; }
    public int? SpamRetentionDays { get; set; }
    public int? LogRetentionDays { get; set; }
    public string[]? AllowIps { get; set; }
    public string[]? AllowEmails { get; set; }
    public string[]? BlockIps { get; set; }
    public string[]? BlockEmails { get; set; }
    public string[]? BlockDomains { get; set; }
    public string[]? CustomSpamPhrases { get; set; }
    public string[]? CustomDisposableDomains { get; set; }
}

/// <summary>Akismet Key 连通验证请求与响应 DTO。</summary>
internal sealed class AkismetVerifyRequest
{
    public string? ApiKey { get; set; }
}

internal sealed class AkismetVerifyResponse
{
    public bool Valid { get; set; }
    public string Status { get; set; } = "";
    public string Message { get; set; } = "";
}

/// <summary>拦截日志列表项与分页响应 DTO。</summary>
internal sealed class AntiSpamEventItem
{
    public long Id { get; set; }
    public long? CommentId { get; set; }
    public long ContentId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string Source { get; set; } = "";
    public string Engine { get; set; } = "";
    public string SuggestedVerdict { get; set; } = "";
    public string FinalStatus { get; set; } = "";
    public int Score { get; set; }
    public int DimensionsHit { get; set; }
    public List<AntiSpamSignal> Signals { get; set; } = [];
    public string IpDisplay { get; set; } = "";
    public string EmailDomain { get; set; } = "";
    public string UrlDomain { get; set; } = "";
    public string AuthorName { get; set; } = "";
    public string BodyExcerpt { get; set; } = "";
    public string FeedbackStatus { get; set; } = "";
}

internal sealed class AntiSpamEventPageResponse
{
    public List<AntiSpamEventItem> Items { get; set; } = [];
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int Total { get; set; }
}

/// <summary>来源信誉榜列表项与响应 DTO。</summary>
internal sealed class AntiSpamReputationItem
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    public string DisplayKey { get; set; } = "";
    public double EffectiveSpamWeight { get; set; }
    public double EffectiveHamWeight { get; set; }
    public int SpamEvents { get; set; }
    public int HamEvents { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class AntiSpamReputationListResponse
{
    public List<AntiSpamReputationItem> Items { get; set; } = [];
    public int Total { get; set; }
}

/// <summary>本地评分沙盒测试请求与响应 DTO。</summary>
internal sealed class AntiSpamSandboxRequest
{
    public string AuthorName { get; set; } = "";
    public string AuthorEmail { get; set; } = "";
    public string AuthorUrl { get; set; } = "";
    public string Body { get; set; } = "";
    public string IpAddress { get; set; } = "";
    public string UserAgent { get; set; } = "";
    public bool IsAuthenticated { get; set; }
    public bool HasApprovedHistory { get; set; }
}

internal sealed class AntiSpamSandboxResponse
{
    public string Verdict { get; set; } = "";
    public string Engine { get; set; } = "";
    public int Score { get; set; }
    public int PositiveDimensionsHit { get; set; }
    public bool DiscardRecommended { get; set; }
    public List<AntiSpamDimensionScore> Dimensions { get; set; } = [];
    public List<AntiSpamSignal> Signals { get; set; } = [];
}

/// <summary>快捷名单添加请求 DTO。</summary>
internal sealed class QuickListEntryRequest
{
    public string ListType { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>通用简单状态响应 DTO。</summary>
internal sealed class AntiSpamStatusMessage
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>源生成 JSON 序列化上下文。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AntiSpamSettings))]
[JsonSerializable(typeof(AntiSpamScanState))]
[JsonSerializable(typeof(AntiSpamSignal))]
[JsonSerializable(typeof(List<AntiSpamSignal>))]
[JsonSerializable(typeof(AntiSpamRequestSnapshot))]
[JsonSerializable(typeof(AntiSpamFeedbackPayload))]
[JsonSerializable(typeof(AntiSpamRecheckPayload))]
[JsonSerializable(typeof(AntiSpamScanPayload))]
[JsonSerializable(typeof(AntiSpamOverviewResponse))]
[JsonSerializable(typeof(AntiSpamSettingsView))]
[JsonSerializable(typeof(AntiSpamSettingsUpdateRequest))]
[JsonSerializable(typeof(AkismetVerifyRequest))]
[JsonSerializable(typeof(AkismetVerifyResponse))]
[JsonSerializable(typeof(AntiSpamEventPageResponse))]
[JsonSerializable(typeof(AntiSpamReputationListResponse))]
[JsonSerializable(typeof(AntiSpamSandboxRequest))]
[JsonSerializable(typeof(AntiSpamSandboxResponse))]
[JsonSerializable(typeof(QuickListEntryRequest))]
[JsonSerializable(typeof(AntiSpamStatusMessage))]
internal sealed partial class AntiSpamJson : JsonSerializerContext;
