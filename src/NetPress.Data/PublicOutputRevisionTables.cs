using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace NetPress.Data;

/// <summary>公开输出版本使用的存储表及各数据库提供者共用的跟踪范围。</summary>
public static class PublicOutputRevisionTables
{
    /// <summary>保存已提交公开输出版本的内部表。</summary>
    public const string Name = "__netpress_public_output_revision";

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
