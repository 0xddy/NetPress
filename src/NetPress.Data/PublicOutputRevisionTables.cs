using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace NetPress.Data;

/// <summary>公开输出版本使用的存储表及各数据库提供者共用的跟踪范围。</summary>
public static class PublicOutputRevisionTables
{
    /// <summary>保存已提交公开输出版本的内部表。</summary>
    public const string Name = "__netpress_public_output_revision";

    /// <summary>同时存放公开数据与后台状态的文档表。</summary>
    public const string Documents = "plugin_documents";

    /// <summary>混合用途表内只供统计、凭据和认证使用的列。其他列的变更继续跟踪。</summary>
    public static IReadOnlyList<string> OperationalColumns(string table) => table switch
    {
        "netpress_redirection_rules" => ["hits", "last_access"],
        "netpress_redirection_configuration" => ["rss_token"],
        "users" => ["access_failed_count", "concurrency_stamp", "password_hash", "security_stamp"],
        _ => [],
    };

    /// <summary>审计快照与编辑器访问记录不参与公开查询。文档移动到或移出这些集合时仍跟踪。</summary>
    public static string DocumentChangeCondition(string action, Func<string, string, string, string> equals)
    {
        string Operational(string row)
        {
            string Match(string column, string value) => equals(row, column, value);
            return $"(({Match("plugin_id", "netpress.audit")} AND {Match("collection", "shell")} AND {Match("key", "last")}) OR " +
                $"({Match("plugin_id", "netpress.classic-editor")} AND {Match("collection", "last-editor")}))";
        }

        return action switch
        {
            "INSERT" => $"NOT {Operational("NEW")}",
            "UPDATE" => $"NOT ({Operational("OLD")} AND {Operational("NEW")})",
            "DELETE" => $"NOT {Operational("OLD")}",
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
    }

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
            // 任务队列、访问日志、认证凭据及重定向校准快照不参与公开输出。
            .Select(static table => (table, table.Name is not ("jobs" or "audit_log" or "netpress_redirection_logs"
                or "netpress_redirection_content_urls" or "access_tokens" or "oauth_authorizations" or "oauth_tokens" or "user_tokens"
                or "__netpress_time_zone_intervals" or "__netpress_cache_revision" or Name)));
    }
}
