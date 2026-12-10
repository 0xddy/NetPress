using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Audit;

/// <summary>审计动作名（35 P26「动作」列）。核心只写这些；插件可以写自己的动作名。</summary>
public static class AuditActions
{
    /// <summary>新建。</summary>
    public const string Create = "create";

    /// <summary>修改。</summary>
    public const string Update = "update";

    /// <summary>删除。</summary>
    public const string Delete = "delete";

    /// <summary>状态迁移。</summary>
    public const string Status = "status";

    /// <summary>发布。</summary>
    public const string Publish = "publish";

    /// <summary>从修订恢复。</summary>
    public const string Restore = "restore";

    /// <summary>启用（插件）。</summary>
    public const string Enable = "enable";

    /// <summary>停用（插件）。</summary>
    public const string Disable = "disable";

    /// <summary>安装。</summary>
    public const string Install = "install";

    /// <summary>卸载。</summary>
    public const string Uninstall = "uninstall";

    /// <summary>切换主题。</summary>
    public const string Theme = "theme";

    /// <summary>改设置。</summary>
    public const string Settings = "settings";

    /// <summary>改角色。</summary>
    public const string Roles = "roles";

    /// <summary>登录。</summary>
    public const string Login = "login";

    /// <summary>导入（WXR）。</summary>
    public const string Import = "import";

    /// <summary>导出（WXR）。</summary>
    public const string Export = "export";

    /// <summary>核心用到的全部动作名，按界面上的排列顺序。</summary>
    public static IReadOnlyList<string> All { get; } =
        [Create, Update, Delete, Status, Publish, Restore, Enable, Disable, Install, Uninstall, Theme, Settings, Roles, Login];
}

/// <summary>审计对象类型名（35 P26「对象」列的前半）。内容与术语带子类型：<c>content:post</c>、<c>term:category</c>。</summary>
public static class AuditObjectTypes
{
    /// <summary>用户。</summary>
    public const string User = "user";

    /// <summary>媒体。</summary>
    public const string Media = "media";

    /// <summary>评论。</summary>
    public const string Comment = "comment";

    /// <summary>插件。</summary>
    public const string Plugin = "plugin";

    /// <summary>主题。</summary>
    public const string Theme = "theme";

    /// <summary>设置。</summary>
    public const string Settings = "settings";

    /// <summary>角色。</summary>
    public const string Role = "role";

    /// <summary>整个站点（导入 / 导出这类不针对某一条对象的操作）。</summary>
    public const string Site = "site";

    /// <summary>某个内容类型：<c>content:{类型}</c>。</summary>
    /// <param name="type">内容类型名。</param>
    /// <returns>对象类型名。</returns>
    public static string Content(string type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        return "content:" + type;
    }

    /// <summary>某个分类法：<c>term:{分类法}</c>。</summary>
    /// <param name="taxonomy">分类法名。</param>
    /// <returns>对象类型名。</returns>
    public static string Term(string taxonomy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        return "term:" + taxonomy;
    }

    /// <summary>对象类型名的前缀（<c>content:post</c> → <c>content</c>）。</summary>
    /// <param name="objectType">对象类型名。</param>
    /// <returns>前缀。</returns>
    public static string Group(string objectType)
    {
        ArgumentNullException.ThrowIfNull(objectType);
        var i = objectType.IndexOf(':', StringComparison.Ordinal);
        return i < 0 ? objectType : objectType[..i];
    }

    /// <summary>对象类型名的子类型（<c>content:post</c> → <c>post</c>）；没有子类型为 <see langword="null"/>。</summary>
    /// <param name="objectType">对象类型名。</param>
    /// <returns>子类型。</returns>
    public static string? Subtype(string objectType)
    {
        ArgumentNullException.ThrowIfNull(objectType);
        var i = objectType.IndexOf(':', StringComparison.Ordinal);
        return i < 0 || i == objectType.Length - 1 ? null : objectType[(i + 1)..];
    }
}

/// <summary>审计日志里的一条记录（35 P26）。不可变。</summary>
public sealed record AuditEntry
{
    /// <summary>内部主键。</summary>
    public required long Id { get; init; }

    /// <summary>发生时间。</summary>
    public required DateTimeOffset At { get; init; }

    /// <summary>动作人的用户 ID；后台任务、命令行等没有用户时为 <see langword="null"/>。</summary>
    public long? UserId { get; init; }

    /// <summary>动作人的登录名；没有用户时为空串（界面显示「系统」）。</summary>
    public string UserName { get; init; } = "";

    /// <summary>动作，见 <see cref="AuditActions"/>。</summary>
    public required string Action { get; init; }

    /// <summary>对象类型，见 <see cref="AuditObjectTypes"/>。</summary>
    public required string ObjectType { get; init; }

    /// <summary>对象 ID（内容 ID、插件 ID、设置键……）；没有具体对象为 <see langword="null"/>。</summary>
    public string? ObjectId { get; init; }

    /// <summary>对象标题（内容标题、用户显示名、文件名……）。</summary>
    public string? ObjectTitle { get; init; }

    /// <summary>一句话摘要（界面「改动摘要」列）。</summary>
    public string Summary { get; init; } = "";

    /// <summary>详情：前后值或改动摘要的 JSON；没有为 <see langword="null"/>。</summary>
    public JsonElement? Details { get; init; }

    /// <summary>来源 IP；没有请求时为 <see langword="null"/>。</summary>
    public string? Ip { get; init; }

    /// <summary>是否由系统（后台任务、命令行）发起。</summary>
    public bool IsSystem => UserId is null;
}

/// <summary>要写入审计日志的一条记录。<see cref="UserId"/> 与 <see cref="UserName"/> 为空即记为系统。</summary>
public sealed record AuditEntryDraft
{
    /// <summary>动作，见 <see cref="AuditActions"/>。</summary>
    public required string Action { get; init; }

    /// <summary>对象类型，见 <see cref="AuditObjectTypes"/>。</summary>
    public required string ObjectType { get; init; }

    /// <summary>对象 ID。</summary>
    public string? ObjectId { get; init; }

    /// <summary>对象标题。</summary>
    public string? ObjectTitle { get; init; }

    /// <summary>一句话摘要。</summary>
    public string Summary { get; init; } = "";

    /// <summary>详情 JSON（前后值或改动摘要）。</summary>
    public JsonElement? Details { get; init; }

    /// <summary>动作人的用户 ID；不给记为系统。</summary>
    public long? UserId { get; init; }

    /// <summary>动作人的登录名；不给记为系统。</summary>
    public string? UserName { get; init; }

    /// <summary>来源 IP。</summary>
    public string? Ip { get; init; }

    /// <summary>发生时间；不给取当前时间。</summary>
    public DateTimeOffset? At { get; init; }
}

/// <summary>审计日志查询。不可变。</summary>
public sealed record AuditQuery
{
    /// <summary>默认每页条数。</summary>
    public const int DefaultPageSize = 20;

    /// <summary>每页上限。</summary>
    public const int MaxPageSize = 200;

    /// <summary>导出 CSV 的行数上限。</summary>
    public const int ExportLimit = 10_000;

    /// <summary>这个时刻起（含）。</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>这个时刻止（含）。</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>只要这个动作人；<c>0</c> 表示只要系统记录。</summary>
    public long? UserId { get; init; }

    /// <summary>只要这个对象类型；写前缀（如 <c>content</c>）时包含它的全部子类型。</summary>
    public string? ObjectType { get; init; }

    /// <summary>只要这个动作。</summary>
    public string? Action { get; init; }

    /// <summary>对象标题、摘要或登录名包含。</summary>
    public string? Search { get; init; }

    /// <summary>页码，从 1 起。</summary>
    public int Page { get; init; } = 1;

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; } = DefaultPageSize;

    /// <summary>分页。</summary>
    /// <param name="page">页码。</param>
    /// <param name="size">每页条数。</param>
    /// <returns>查询。</returns>
    public AuditQuery Paged(int page, int size = DefaultPageSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        return this with { Page = page, PageSize = Math.Min(size, MaxPageSize) };
    }
}

/// <summary>一页审计记录，按时间倒序。</summary>
/// <param name="Items">本页记录。</param>
/// <param name="Page">页码。</param>
/// <param name="PageSize">每页条数。</param>
/// <param name="Total">总条数。</param>
public sealed record AuditPage(IReadOnlyList<AuditEntry> Items, int Page, int PageSize, int Total)
{
    /// <summary>总页数。</summary>
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

/// <summary>审计日志里出现过的一个动作人（筛选下拉用）。</summary>
/// <param name="UserId">用户 ID；系统为 <see langword="null"/>。</param>
/// <param name="UserName">登录名；系统为空串。</param>
/// <param name="Count">记录条数。</param>
public sealed record AuditActor(long? UserId, string UserName, int Count);

/// <summary>
/// 审计日志（35 P26）：谁在什么时候对哪个对象做了什么。核心订阅各子系统的 Action 钩子写入，
/// 插件也可以直接写自己的记录。写入失败不应该影响业务，所以在钩子处理器里调用时要吞掉异常并记日志。
/// </summary>
public interface IAuditLog
{
    /// <summary>写一条记录。</summary>
    /// <param name="draft">记录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    Task AppendAsync(AuditEntryDraft draft, CancellationToken cancellationToken = default);

    /// <summary>查一页，按时间倒序。</summary>
    /// <param name="query">查询。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果页。</returns>
    Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default);

    /// <summary>日志里出现过的动作人（按条数倒序），给筛选下拉用。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>动作人。</returns>
    Task<IReadOnlyList<AuditActor>> ActorsAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// 插件或模块向审计模块声明的设置脱敏规则（仅影响审计日志记录，不改变设置读写行为）。
/// 规则按 <see cref="SettingKey"/> 合并：任一注册将其标记为整组敏感或命中任一字段规则即执行脱敏。
/// </summary>
public sealed partial class AuditSensitiveSetting
{
    private AuditSensitiveSetting(string settingKey, bool redactAll, IReadOnlyList<string> fields)
    {
        SettingKey = settingKey;
        RedactAll = redactAll;
        Fields = fields;
    }

    /// <summary>设置键（与 <see cref="Settings.ISettingStore"/> 保存时使用的键一致）。</summary>
    public string SettingKey { get; }

    /// <summary>是否对该设置键整组隐藏变更详情（仅保留保存/删除事件元数据）。</summary>
    public bool RedactAll { get; }

    /// <summary>
    /// 声明为敏感的字段模式列表；当 <see cref="RedactAll"/> 为 <see langword="true"/> 时为空。
    /// 不含未转义 <c>.</c> 的裸字段名在该设置任意嵌套层级生效；含未转义 <c>.</c> 的路径从该设置根部起按段精确匹配，
    /// 单个 <c>*</c> 段匹配任意一个对象成员名或数组元素；字面量里的 <c>.</c>、<c>*</c>、<c>\</c> 使用反斜杠转义。
    /// </summary>
    public IReadOnlyList<string> Fields { get; }

    /// <summary>声明某组设置里的指定字段或嵌套路径在审计日志中必须脱敏。</summary>
    /// <param name="settingKey">设置键（小写字母开头，仅含小写字母、数字、点、连字符、下划线，长度不超过 200）。</param>
    /// <param name="fields">字段名或点分路径模式，至少包含一项且不允许裸 <c>*</c>。</param>
    /// <returns>设置脱敏声明。</returns>
    public static AuditSensitiveSetting ForFields(string settingKey, IEnumerable<string> fields)
    {
        ValidateSettingKey(settingKey);
        ArgumentNullException.ThrowIfNull(fields);

        var copy = new List<string>();
        foreach (var field in fields)
        {
            ValidatePattern(field);
            copy.Add(field);
        }

        if (copy.Count == 0)
        {
            throw new ArgumentException("至少需要声明一个敏感字段或路径。", nameof(fields));
        }

        return new AuditSensitiveSetting(settingKey, redactAll: false, [.. copy]);
    }

    /// <summary>声明整组设置均为敏感配置：审计日志仅记录事件本身，不记录任何属性名与前后值。</summary>
    /// <param name="settingKey">设置键（小写字母开头，仅含小写字母、数字、点、连字符、下划线，长度不超过 200）。</param>
    /// <returns>整组设置脱敏声明。</returns>
    public static AuditSensitiveSetting WholeSetting(string settingKey)
    {
        ValidateSettingKey(settingKey);
        return new AuditSensitiveSetting(settingKey, redactAll: true, []);
    }

    private static void ValidateSettingKey(string settingKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingKey);
        if (settingKey.Length > 200 || !SettingKeyPattern().IsMatch(settingKey))
        {
            throw new ArgumentException($"设置键「{settingKey}」不合法：必须以小写字母开头，仅含小写字母、数字、点、连字符或下划线，且长度不超过 200。", nameof(settingKey));
        }
    }

    private static void ValidatePattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            throw new ArgumentException("敏感字段声明不能为空或空白。", nameof(pattern));
        }

        var segmentCount = 0;
        var segmentHasContent = false;
        var segmentIsWildcard = false;
        var segmentHasLiteral = false;
        var lastSegmentWasWildcard = false;

        for (var i = 0; i < pattern.Length; i++)
        {
            var ch = pattern[i];
            if (ch == '\\')
            {
                if (i + 1 >= pattern.Length)
                {
                    throw new ArgumentException($"敏感字段模式「{pattern}」末尾存在孤立的反斜杠转义符。", nameof(pattern));
                }

                var escaped = pattern[++i];
                if (escaped is not ('.' or '*' or '\\'))
                {
                    throw new ArgumentException($"敏感字段模式「{pattern}」包含不支持的转义序列「\\{escaped}」，仅支持 \\.、\\*、\\\\。", nameof(pattern));
                }

                if (segmentIsWildcard)
                {
                    throw new ArgumentException($"敏感字段模式「{pattern}」中的通配符 * 必须独占整个路径段。", nameof(pattern));
                }

                segmentHasContent = true;
                segmentHasLiteral = true;
                continue;
            }

            if (ch == '.')
            {
                if (!segmentHasContent)
                {
                    throw new ArgumentException($"敏感字段模式「{pattern}」包含空路径段。", nameof(pattern));
                }

                segmentCount++;
                lastSegmentWasWildcard = segmentIsWildcard;
                segmentHasContent = false;
                segmentIsWildcard = false;
                segmentHasLiteral = false;
                continue;
            }

            if (ch == '*')
            {
                if (segmentHasLiteral || segmentIsWildcard)
                {
                    throw new ArgumentException($"敏感字段模式「{pattern}」中的通配符 * 必须独占整个路径段。", nameof(pattern));
                }

                segmentHasContent = true;
                segmentIsWildcard = true;
                continue;
            }

            if (segmentIsWildcard)
            {
                throw new ArgumentException($"敏感字段模式「{pattern}」中的通配符 * 必须独占整个路径段。", nameof(pattern));
            }

            segmentHasContent = true;
            segmentHasLiteral = true;
        }

        if (!segmentHasContent)
        {
            throw new ArgumentException($"敏感字段模式「{pattern}」包含空路径段。", nameof(pattern));
        }

        segmentCount++;
        lastSegmentWasWildcard = segmentIsWildcard;
        if (segmentCount == 1 && lastSegmentWasWildcard)
        {
            throw new ArgumentException("不支持以单段 * 声明敏感字段；如需对整组设置脱敏，请改用 AddAuditSensitiveSetting。", nameof(pattern));
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SettingKeyPattern();
}

/// <summary>在 <see cref="Plugin.ConfigureServices"/> 中为审计日志声明插件自有的敏感设置规则。</summary>
public static class AuditServiceCollectionExtensions
{
    /// <summary>为指定设置键追加一组在审计日志中需脱敏的字段名或嵌套路径模式（与内置启发式及同一键上的其他声明取并集）。</summary>
    /// <param name="services">当前 Shell 的服务集合。</param>
    /// <param name="settingKey">设置键。</param>
    /// <param name="fields">字段名（任意深度生效）或以根为起点的点分路径（如 <c>connections.*.dsn</c>）。</param>
    /// <returns>同一个服务集合，便于链式调用。</returns>
    public static IServiceCollection AddAuditSensitiveSettingFields(this IServiceCollection services, string settingKey, params string[] fields)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(fields);
        services.AddSingleton(AuditSensitiveSetting.ForFields(settingKey, fields));
        return services;
    }

    /// <summary>将指定设置键声明为整组敏感：审计日志仅记录变更事件，不写入任何属性值与属性列表。</summary>
    /// <param name="services">当前 Shell 的服务集合。</param>
    /// <param name="settingKey">设置键。</param>
    /// <returns>同一个服务集合，便于链式调用。</returns>
    public static IServiceCollection AddAuditSensitiveSetting(this IServiceCollection services, string settingKey)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(AuditSensitiveSetting.WholeSetting(settingKey));
        return services;
    }
}
