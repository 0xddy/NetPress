using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NetPress.Diagnostics;

namespace NetPress.Data.MySql;

/// <summary>核心和插件表的写入在启用观察后同一事务内更新缓存代数，回滚不会发布失效。</summary>
internal static class MySqlWriteTracking
{
    private const string TableName = "__netpress_cache_revision";

    internal const string CreateRevisionTable = """
        CREATE TABLE IF NOT EXISTS __netpress_cache_revision (
            id TINYINT NOT NULL PRIMARY KEY,
            revision BIGINT NOT NULL,
            observing SMALLINT NOT NULL DEFAULT 0
        ) ENGINE=InnoDB;
        INSERT IGNORE INTO __netpress_cache_revision (id, revision) VALUES (1, 1);
        """;

    private static readonly HashSet<string> ExcludedTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "user_tokens",
        "access_tokens",
        "oauth_applications",
        "oauth_authorizations",
        "oauth_scopes",
        "oauth_tokens",
        "search_documents",
    };

    internal static async Task EnsureAsync(DbContext database, CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlRawAsync(CreateRevisionTable, cancellationToken);
        await database.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = database.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '__netpress_cache_revision' AND COLUMN_NAME = 'observing'";
            if (Convert.ToInt64(await command.ExecuteObservedScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture) == 0)
            {
                command.CommandText = $"ALTER TABLE {TableName} ADD COLUMN observing SMALLINT NOT NULL DEFAULT 0;";
                await command.ExecuteObservedNonQueryAsync(cancellationToken);
            }

            command.CommandText = $"UPDATE {TableName} SET revision = 1 WHERE id = 1 AND revision < 1;";
            await command.ExecuteObservedNonQueryAsync(cancellationToken);

            var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            command.CommandText = "SELECT TRIGGER_NAME, ACTION_STATEMENT FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = DATABASE()";
            await using (var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                    existing.Add(reader.GetString(0), reader.GetString(1));
            }

            foreach (var table in database.Model.GetEntityTypes().Select(static entity => entity.GetTableName()).OfType<string>().Distinct(StringComparer.Ordinal))
            {
                if (ShouldSkip(table))
                {
                    foreach (var action in new[] { "INSERT", "UPDATE", "DELETE" })
                    {
                        var name = TriggerName(table, action);
                        if (existing.ContainsKey(name))
                            await database.Database.ExecuteSqlRawAsync(DropTriggerSql(name), cancellationToken);
                    }

                    continue;
                }

                foreach (var action in new[] { "INSERT", "UPDATE", "DELETE" })
                {
                    var name = TriggerName(table, action);
                    if (existing.TryGetValue(name, out var statement))
                    {
                        if (statement.Contains("observing = 1", StringComparison.OrdinalIgnoreCase))
                            continue;
                        await database.Database.ExecuteSqlRawAsync(DropTriggerSql(name), cancellationToken);
                    }

                    await database.Database.ExecuteSqlRawAsync(TriggerSql(table, action), cancellationToken);
                }
            }
        }
        finally
        {
            await database.Database.CloseConnectionAsync();
        }
    }

    private static bool ShouldSkip(string table) =>
        table.StartsWith("__netpress_", StringComparison.OrdinalIgnoreCase) || ExcludedTables.Contains(table);

    internal static string DropTriggerSql(string name) => $"DROP TRIGGER IF EXISTS `{name.Replace("`", "``", StringComparison.Ordinal)}`;";

    internal static string TriggerSql(string table, string action) =>
        $"CREATE TRIGGER `{TriggerName(table, action)}` AFTER {action} ON `{table.Replace("`", "``", StringComparison.Ordinal)}` FOR EACH ROW UPDATE __netpress_cache_revision SET revision = revision + 1 WHERE id = 1 AND observing = 1;";

    private static string TriggerName(string table, string action) =>
        "np_cache_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(table)))[..32] + "_" + action.ToLowerInvariant();
}
