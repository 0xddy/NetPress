namespace NetPress.Plugins.Redirection;

/// <summary>稳定的插件和能力标识。</summary>
public static class RedirectionIds
{
    public const string Plugin = "netpress.redirection";
    public const string Api = "/api/netpress.redirection/v1";
    public const string View = "redirection:view";
    public const string Edit = "redirection:edit";
    public const string Logs = "redirection:logs";
    public const string DeleteLogs = "redirection:logs-delete";
    public const string Settings = "redirection:settings";
    public const string Import = "redirection:import";
    public const string Export = "redirection:export";
}

/// <summary>规则编辑和导入导出的统一形状；统计字段只读，保存时不覆盖。</summary>
public sealed class RedirectRule
{
    public long Id { get; set; }
    public long Version { get; set; }
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public bool Regex { get; set; }
    public bool IgnoreCase { get; set; } = true;
    public bool IgnoreSlash { get; set; } = true;
    public string Query { get; set; } = "exact";
    public string Match { get; set; } = "url";
    public RuleCondition Condition { get; set; } = new();
    public string Action { get; set; } = "url";
    public int Code { get; set; } = 301;
    public string Target { get; set; } = "";
    public string UnmatchedTarget { get; set; } = "";
    public long GroupId { get; set; }
    public int Position { get; set; }
    public bool Enabled { get; set; } = true;
    public bool ExcludeLogs { get; set; }
    public long Hits { get; set; }
    public DateTime? LastAccess { get; set; }
}

/// <summary>条件参数，Name 为 Cookie/请求头/自定义过滤器名，Value 为匹配值。</summary>
public sealed class RuleCondition
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public bool Regex { get; set; }
}

/// <summary>分组；Module 1 为原生执行，2/3 为 Apache/Nginx 导出。</summary>
public sealed class RedirectGroup
{
    public long Id { get; set; }
    public long Version { get; set; }
    public string Name { get; set; } = "";
    public int Module { get; set; } = 1;
    public bool Enabled { get; set; } = true;
    public int Position { get; set; }
    public long Count { get; set; }
}

/// <summary>设置不包含 RSS 密钥；Version 用于并发保护。</summary>
public sealed class RedirectionSettings
{
    public long Version { get; set; }
    public bool SetupComplete { get; set; }
    public int RedirectLogDays { get; set; } = 7;
    public int NotFoundLogDays { get; set; } = 7;
    public string IpLogging { get; set; } = "none";
    public string IpSource { get; set; } = "REMOTE_ADDR";
    public IReadOnlyList<string> IpSources { get; set; } = [];
    public IReadOnlyList<string> TrustedProxies { get; set; } = [];
    public bool LogExternalRedirects { get; set; }
    public bool LogHeaders { get; set; }
    public bool TrackHits { get; set; } = true;
    public bool TrackLastAccess { get; set; } = true;
    public IReadOnlyList<string> MonitorTypes { get; set; } = ["post", "page"];
    public bool MonitorTrash { get; set; }
    public long MonitorGroupId { get; set; }
    public bool AssociatedRedirects { get; set; }
    public string AssociatedPath { get; set; } = "";
    public bool DefaultRegex { get; set; }
    public bool DefaultIgnoreCase { get; set; } = true;
    public bool DefaultIgnoreSlash { get; set; } = true;
    public string DefaultQuery { get; set; } = "exact";
    public string AutoTarget { get; set; } = "/$hex$";
    public int HttpCacheSeconds { get; set; }
    public bool ObjectCache { get; set; } = true;
    public SiteRules Site { get; set; } = new();
}

/// <summary>公开站点的迁移、规范化与响应头规则。</summary>
public sealed class SiteRules
{
    public string Relocate { get; set; } = "";
    public IReadOnlyList<string> Aliases { get; set; } = [];
    public bool ForceHttps { get; set; }
    public string PreferredDomain { get; set; } = "none";
    public IReadOnlyList<string> OldPermalinks { get; set; } = [];
    public IReadOnlyList<SiteHeader> Headers { get; set; } = [];
}

/// <summary>响应头；Location 为 site、redirect 或 all。</summary>
public sealed class SiteHeader
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string Location { get; set; } = "all";
}

/// <summary>日志读取/导出形状。</summary>
public sealed class RedirectLog
{
    public long Id { get; set; }
    public string Kind { get; set; } = "redirect";
    public DateTime CreatedAt { get; set; }
    public long? RuleId { get; set; }
    public string Url { get; set; } = "";
    public string Target { get; set; } = "";
    public int Code { get; set; }
    public string Method { get; set; } = "GET";
    public string Agent { get; set; } = "";
    public string Referrer { get; set; } = "";
    public string Ip { get; set; } = "";
    public bool? IpAnonymized { get; set; }
    public string Domain { get; set; } = "";
    public string RedirectBy { get; set; } = "";
    public IReadOnlyDictionary<string, string> Headers { get; set; } = new Dictionary<string, string>();
    public long Count { get; set; } = 1;
}

/// <summary>表格查询；GroupBy 仅供日志使用。</summary>
public sealed class TableQuery
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 25;
    public string Search { get; set; } = "";
    public string SearchBy { get; set; } = "url";
    public bool SearchExact { get; set; }
    public string Sort { get; set; } = "id";
    public bool Descending { get; set; } = true;
    public long? GroupId { get; set; }
    public long? RuleId { get; set; }
    public bool? Enabled { get; set; }
    public bool? Regex { get; set; }
    public string Match { get; set; } = "";
    public string Action { get; set; } = "";
    public string LastAccess { get; set; } = "";
    public int? Module { get; set; }
    public string Method { get; set; } = "";
    public string RedirectBy { get; set; } = "";
    public int? Code { get; set; }
    public string GroupBy { get; set; } = "";
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
}

/// <summary>一个分页结果。</summary>
public sealed class TablePage<T>(IReadOnlyList<T> items, int total, int page, int pageSize)
{
    public IReadOnlyList<T> Items { get; set; } = items;
    public int Total { get; set; } = total;
    public int Page { get; set; } = page;
    public int PageSize { get; set; } = pageSize;
}

/// <summary>明确选择的批量操作；AllMatching 必须由界面明确确认。</summary>
public sealed class BulkRequest
{
    public string Action { get; set; } = "";
    public IReadOnlyList<long> Ids { get; set; } = [];
    public bool AllMatching { get; set; }
    public TableQuery Query { get; set; } = new();
    public long? GroupId { get; set; }
    public string Target { get; set; } = "";
    public RedirectRule? Rule { get; set; }
    public bool DeleteLogs { get; set; }
}

/// <summary>导入预览和提交使用相同输入；JSON 分区可选。</summary>
public sealed class ImportRequest
{
    public string Format { get; set; } = "json";
    public string Content { get; set; } = "";
    public long GroupId { get; set; }
    public string Duplicates { get; set; } = "new";
    public string DuplicateMatch { get; set; } = "source";
    public IReadOnlyList<string> Sections { get; set; } = ["redirects", "groups", "logs", "errors_404", "settings"];
}

/// <summary>导出选择；Ids 为空表示选定筛选内的全部数据。</summary>
public sealed class ExportRequest
{
    public string Format { get; set; } = "json";
    public IReadOnlyList<string> Sections { get; set; } = ["redirects"];
    public IReadOnlyList<long> Ids { get; set; } = [];
    public TableQuery Query { get; set; } = new();
    public IReadOnlyList<string> Columns { get; set; } = [];
}

/// <summary>转换器和存储层之间的独立数据包。</summary>
public sealed class TransferBundle
{
    public IReadOnlyList<RedirectRule> Redirects { get; set; } = [];
    public IReadOnlyList<RedirectGroup> Groups { get; set; } = [];
    public IReadOnlyList<RedirectLog> Logs { get; set; } = [];
    public IReadOnlyList<RedirectLog> Errors404 { get; set; } = [];
    public RedirectionSettings? Settings { get; set; }
    public IReadOnlyList<string>? SettingsFields { get; set; }
    public IReadOnlyList<string> Warnings { get; set; } = [];
}

/// <summary>文件预览与下载的结果，Content 保持原始文本。</summary>
public sealed class ExportFile(string fileName, string contentType, string content, IReadOnlyList<string> warnings)
{
    public string FileName { get; set; } = fileName;
    public string ContentType { get; set; } = contentType;
    public string Content { get; set; } = content;
    public IReadOnlyList<string> Warnings { get; set; } = warnings;
}

/// <summary>导入数量与警告；预览不写数据。</summary>
public sealed class ImportReport(int created, int updated, int skipped, int groups, int logs, bool settings, IReadOnlyList<string> warnings)
{
    public IReadOnlyList<ImportPreviewRow> Items { get; set; } = [];
    public int RedirectLogs { get; set; }
    public int NotFoundLogs { get; set; }
    public int GroupsCreated { get; set; }
    public int GroupsUpdated { get; set; }
    public int GroupsSkipped { get; set; }
    public int Created { get; set; } = created;
    public int Updated { get; set; } = updated;
    public int Skipped { get; set; } = skipped;
    public int Groups { get; set; } = groups;
    public int Logs { get; set; } = logs;
    public bool Settings { get; set; } = settings;
    public IReadOnlyList<string> Warnings { get; set; } = warnings;
}

/// <summary>导入预览的有限样本，结果为 created、updated 或 skipped。</summary>
public sealed class ImportPreviewRow
{
    public string Url { get; set; } = "";
    public string Target { get; set; } = "";
    public int Code { get; set; }
    public bool Regex { get; set; }
    public long GroupId { get; set; }
    public string GroupName { get; set; } = "";
    public long? Id { get; set; }
    public string Result { get; set; } = "created";
}

/// <summary>单独保存私密订阅令牌；空值生成新的随机令牌。</summary>
public sealed class RssTokenRequest
{
    public string Token { get; set; } = "";
}

/// <summary>规则模拟或匿名真实 HTTP 检查；真实请求只允许 GET/HEAD。</summary>
public sealed class CheckRequest
{
    public string Url { get; set; } = "/";
    public string Mode { get; set; } = "simulate";
    public int? ExpectedCode { get; set; }
    public string ExpectedTarget { get; set; } = "";
    public long? ExpectedRuleId { get; set; }
    public string Method { get; set; } = "GET";
    public bool Is404 { get; set; }
    public IReadOnlyDictionary<string, string> Headers { get; set; } = new Dictionary<string, string>();
}
