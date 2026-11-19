using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace NetPress.Data;

/// <summary>公开输出版本使用的存储表及各数据库提供者共用的跟踪范围。</summary>
public static class PublicOutputRevisionTables
{
    /// <summary>保存已提交公开输出版本的内部表。</summary>
    public const string Name = "__netpress_public_output_revision";

    /// <summary>一次普通编辑在同一条 UPDATE 中延长编辑版本区间。MySQL 的赋值从左到右求值。</summary>
    public const string EditorialAssignments = """
        editorial_base = CASE WHEN editorial_revision = revision THEN editorial_base ELSE revision END,
        editorial_revision = revision + 1, revision = revision + 1
        """;

    /// <summary>内容更新需原值不变的实际存储列，新增列默认严格比较。</summary>
    public static IEnumerable<string> StrictContentColumns(IEnumerable<string> names) =>
        names.Where(static name => name is not ("title" or "body" or "excerpt" or "version" or "updated_at")).Order(StringComparer.Ordinal);

    /// <summary>列出 EF 关系模型的业务表。任务、审计和数据库内部维护独立于公开输出版本。</summary>
    /// <param name="database">正在迁移的核心或插件上下文。</param>
    public static IEnumerable<ITable> Tracked(DbContext database)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.Model.GetRelationalModel().Tables
            .Where(static table => table.Name is not ("jobs" or "audit_log" or "__netpress_time_zone_intervals"
                or "__netpress_cache_revision" or Name));
    }
}
