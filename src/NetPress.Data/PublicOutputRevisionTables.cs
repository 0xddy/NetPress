using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace NetPress.Data;

/// <summary>公开输出版本使用的存储表及各数据库提供者共用的跟踪范围。</summary>
public static class PublicOutputRevisionTables
{
    /// <summary>保存已提交公开输出版本的内部表。</summary>
    public const string Name = "__netpress_public_output_revision";

    /// <summary>同时存放公开数据与后台状态的文档表。</summary>
    public const string Documents = "plugin_documents";

    /// <summary>同时存放公开已批准与后台待审/垃圾/回收站记录的评论表。</summary>
    public const string Comments = "comments";

    /// <summary>核心混合用途表内只供凭据和认证使用的列。其他列的变更继续跟踪。</summary>
    public static IReadOnlyList<string> OperationalColumns(string table) => table switch
    {
        "users" => ["access_failed_count", "concurrency_stamp", "password_hash", "security_stamp"],
        _ => [],
    };

    /// <summary>汇总表级核心运维列与 EF 模型上显式声明排除的列（按名称字典序去重）。</summary>
    /// <param name="table">EF 关系模型中的目标表。</param>
    /// <returns>不触发公开输出版本推进的列名集合。</returns>
    public static IReadOnlyList<string> OperationalColumns(ITable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        HashSet<string>? excluded = null;
        foreach (var column in OperationalColumns(table.Name))
        {
            (excluded ??= new HashSet<string>(StringComparer.Ordinal)).Add(column);
        }

        foreach (var column in table.Columns)
        {
            if (IsColumnExcluded(column))
            {
                (excluded ??= new HashSet<string>(StringComparer.Ordinal)).Add(column.Name);
            }
        }

        return excluded is null ? [] : [.. excluded.Order(StringComparer.Ordinal)];
    }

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

    /// <summary>
    /// 评论表公开输出变更条件：仅已批准评论的新增、修改或状态进出已批准时推进公开版本；
    /// 待审/垃圾/回收站之间的新增和改态不影响前台页面。删除返回 <see langword="null"/> 以保守覆盖外键级联删除。
    /// </summary>
    public static string? CommentChangeCondition(string action, Func<string, string, string, string> equals)
    {
        return action switch
        {
            "INSERT" => equals("NEW", "status", "approved"),
            "UPDATE" => $"({equals("OLD", "status", "approved")} OR {equals("NEW", "status", "approved")})",
            "DELETE" => null,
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
            // 核心任务队列、审计日志、认证凭据及显式在模型上声明排除的插件表不参与公开输出。
            .Select(static table => (table, !IsCoreOperationalTable(table.Name) && !IsTableExcluded(table)));
    }

    private static bool IsCoreOperationalTable(string name) => name is "jobs" or "audit_log"
        or "content_revisions"
        or "access_tokens" or "oauth_authorizations" or "oauth_tokens" or "user_tokens"
        or "search_documents" or "search_fts"
        or "__netpress_time_zone_intervals" or "__netpress_cache_revision" or Name;

    private static bool IsTableExcluded(ITable table)
    {
        var mappings = table.EntityTypeMappings;
        if (!mappings.Any())
        {
            return false;
        }

        foreach (var mapping in mappings)
        {
            var entity = (IEntityType)mapping.TypeBase;
            if (!IsEntityExcluded(entity))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsEntityExcluded(IEntityType entity)
    {
        if (HasExcludeAnnotation(entity))
        {
            return true;
        }

        // 从属实体（OwnsOne/OwnsMany）默认继承其所属主实体的排除声明；若从属实体映射到他表而其自身主实体未排除，则保持受追踪。
        var current = entity;
        var depth = 0;
        while (current.IsOwned() && depth++ < 16)
        {
            var ownership = current.FindOwnership();
            if (ownership is null)
            {
                return false;
            }

            current = ownership.PrincipalEntityType;
            if (HasExcludeAnnotation(current))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsColumnExcluded(IColumn column)
    {
        var any = false;
        foreach (var mapping in column.PropertyMappings)
        {
            any = true;
            if (!HasExcludeAnnotation(mapping.Property))
            {
                return false;
            }
        }

        return any;
    }

    private static bool HasExcludeAnnotation(IReadOnlyAnnotatable annotatable) =>
        annotatable.FindAnnotation(PublicOutputRevisionModelBuilderExtensions.ExcludeAnnotation)?.Value is true;
}
