using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace NetPress.Data.MySql;

/// <summary>核心和插件表的写入在同一事务内更新缓存代数，回滚不会发布失效。</summary>
internal static class MySqlWriteTracking
{
    internal const string CreateRevisionTable = """
        CREATE TABLE IF NOT EXISTS __netpress_cache_revision (
            id TINYINT NOT NULL PRIMARY KEY,
            revision BIGINT NOT NULL
        ) ENGINE=InnoDB;
        INSERT IGNORE INTO __netpress_cache_revision (id, revision) VALUES (1, 0);
        """;

    internal static async Task EnsureAsync(DbContext database, CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlRawAsync(CreateRevisionTable, cancellationToken);
        var existing = (await database.Database.SqlQueryRaw<string>(
            "SELECT TRIGGER_NAME AS Value FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = DATABASE()")
            .ToArrayAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        foreach (var table in database.Model.GetEntityTypes().Select(static entity => entity.GetTableName()).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (table == "__netpress_time_zone_intervals")
                continue;
            foreach (var action in new[] { "INSERT", "UPDATE", "DELETE" })
            {
                var name = TriggerName(table, action);
                if (!existing.Contains(name))
                    await database.Database.ExecuteSqlRawAsync(TriggerSql(table, action), cancellationToken);
            }
        }
    }

    internal static string TriggerSql(string table, string action) =>
        $"CREATE TRIGGER `{TriggerName(table, action)}` AFTER {action} ON `{table.Replace("`", "``", StringComparison.Ordinal)}` FOR EACH ROW UPDATE __netpress_cache_revision SET revision = revision + 1 WHERE id = 1;";

    private static string TriggerName(string table, string action) =>
        "np_cache_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(table)))[..32] + "_" + action.ToLowerInvariant();
}
