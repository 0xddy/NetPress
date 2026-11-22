using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace NetPress.Data;

/// <summary>公开输出版本使用的存储表及各数据库提供者共用的跟踪范围。</summary>
public static class PublicOutputRevisionTables
{
    /// <summary>保存已提交公开输出版本的内部表。</summary>
    public const string Name = "__netpress_public_output_revision";

    /// <summary>重定向规则表。规则内容影响公开输出，访问统计独立更新。</summary>
    public const string RedirectRules = "netpress_redirection_rules";

    /// <summary>规则表内不影响公开输出的访问统计列。</summary>
    public static IReadOnlyList<string> RedirectStatistics { get; } = ["hits", "last_access"];

    /// <summary>一次普通编辑在同一条 UPDATE 中延长编辑版本区间。MySQL 的赋值从左到右求值。</summary>
    public const string EditorialAssignments = """
        editorial_base = CASE WHEN editorial_revision = revision THEN editorial_base ELSE revision END,
        editorial_revision = revision + 1, revision = revision + 1
        """;

    /// <summary>内容更新需原值不变的实际存储列，新增列默认严格比较。</summary>
    public static IEnumerable<string> StrictContentColumns(IEnumerable<string> names) =>
        names.Where(static name => name is not ("title" or "body" or "excerpt" or "version" or "updated_at")).Order(StringComparer.Ordinal);

    /// <summary>列出模型中的表及其公开输出跟踪状态，以便升级时移除不再需要的触发器。</summary>
    /// <param name="database">正在迁移的核心或插件上下文。</param>
    public static IEnumerable<(ITable Table, bool Tracked)> Enumerate(DbContext database)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.Model.GetRelationalModel().Tables
            // 请求结束时写入的访问日志不会改变公开内容或重定向规则。
            .Select(static table => (table, table.Name is not ("jobs" or "audit_log" or "netpress_redirection_logs"
                or "__netpress_time_zone_intervals" or "__netpress_cache_revision" or Name)));
    }
}
