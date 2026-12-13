using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace NetPress.Data;

/// <summary>公开输出版本使用的存储表及各数据库提供者共用的跟踪范围。</summary>
public static class PublicOutputRevisionTables
{
    /// <summary>保存已提交公开输出版本的内部表。</summary>
    public const string Name = "__netpress_public_output_revision";

    /// <summary>MySQL 通用对象缓存版本使用的内部表。</summary>
    public const string GenericCacheName = "__netpress_cache_revision";

    /// <summary>同时存放公开数据与后台状态的文档表。</summary>
    public const string Documents = "plugin_documents";

    /// <summary>同时存放公开已批准与后台待审/垃圾/回收站记录的评论表。</summary>
    public const string Comments = "comments";

    /// <summary>核心混合用途表内只供凭据和认证使用的列。其他列的变更继续跟踪。</summary>
    public static IReadOnlyList<string> OperationalColumns(string table) => table switch
    {
        "users" => ["access_failed_count", "concurrency_stamp", "password_hash", "security_stamp"],
        "user_profiles" => ["last_login_at", "last_login_ip"],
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

    /// <summary>判断插件文档是否属于不参与公开输出的后台运维文档。</summary>
    public static bool IsOperationalDocument(string? pluginId, string? collection, string? key) =>
        (string.Equals(pluginId, "netpress.audit", StringComparison.Ordinal)
            && string.Equals(collection, "shell", StringComparison.Ordinal)
            && string.Equals(key, "last", StringComparison.Ordinal))
        || (string.Equals(pluginId, "netpress.classic-editor", StringComparison.Ordinal)
            && string.Equals(collection, "last-editor", StringComparison.Ordinal));

    /// <summary>判断内容列是否允许在已发布且无密码文章上走普通编辑（SWR）版本推进。</summary>
    public static bool IsEditorialContentColumn(string columnName) =>
        columnName is "title" or "body" or "excerpt" or "version" or "updated_at";

    /// <summary>内容更新需原值不变的实际存储列，新增列默认严格比较。</summary>
    public static IEnumerable<string> StrictContentColumns(IEnumerable<string> names) =>
        names.Where(static name => !IsEditorialContentColumn(name)).Order(StringComparer.Ordinal);

    /// <summary>列出模型中的表及其公开输出跟踪状态。</summary>
    /// <param name="database">核心或插件上下文。</param>
    public static IEnumerable<(ITable Table, bool Tracked)> Enumerate(DbContext database)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.Model.GetRelationalModel().Tables
            // 核心任务队列、审计日志、历史修订、认证凭据及显式在模型上声明排除的插件表不参与公开输出。
            .Select(static table => (table, IsPublicTracked(table)));
    }

    /// <summary>判断关系表是否参与公开输出版本追踪。</summary>
    public static bool IsPublicTracked(ITable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return !IsCoreOperationalTable(table.Name) && !IsTableExcluded(table);
    }

    /// <summary>判断表是否参与 MySQL 通用对象缓存版本追踪。</summary>
    public static bool IsGenericCacheTracked(string tableName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        return !IsGenericCacheExcludedTable(tableName);
    }

    /// <summary>判断表名是否为不参与公开输出追踪的核心运维或内部表。</summary>
    public static bool IsCoreOperationalTable(string name) => name is "jobs" or "audit_log"
        or "content_revisions"
        or "access_tokens" or "oauth_authorizations" or "oauth_tokens" or "user_tokens"
        or "search_documents" or "search_fts"
        or "__netpress_time_zone_intervals" or GenericCacheName or Name
        || name.StartsWith("__EFMigrationsHistory", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("__efmigrations", StringComparison.OrdinalIgnoreCase);

    private static bool IsGenericCacheExcludedTable(string name) => name.ToLowerInvariant() is
        "audit_log" or "jobs" or "content_revisions"
        or "user_tokens" or "access_tokens" or "oauth_applications" or "oauth_authorizations"
        or "oauth_scopes" or "oauth_tokens" or "search_documents" or "search_fts"
        or "__netpress_time_zone_intervals" or GenericCacheName or Name
        || name.StartsWith("__efmigrations", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase);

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
