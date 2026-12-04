using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Diagnostics;

namespace NetPress.Data.MySql;

/// <summary>核心和插件表的写入在启用观察后同一事务内更新缓存代数，回滚不会发布失效。</summary>
internal static partial class MySqlWriteTracking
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
        var sql = database.GetService<ISqlGenerationHelper>();
        var revision = sql.DelimitIdentifier(TableName);
        await database.Database.ExecuteSqlRawAsync(CreateRevisionTable, cancellationToken);
        await database.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = database.Database.GetDbConnection().CreateCommand();

            Task<int> ExecuteAsync(string text)
            {
                command.CommandText = text;
                return command.ExecuteObservedNonQueryAsync(cancellationToken);
            }

            command.CommandText = "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '__netpress_cache_revision' AND COLUMN_NAME = 'observing'";
            if (Convert.ToInt64(await command.ExecuteObservedScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture) == 0)
            {
                await ExecuteAsync($"ALTER TABLE {revision} ADD COLUMN observing SMALLINT NOT NULL DEFAULT 0;");
            }

            await ExecuteAsync($"UPDATE {revision} SET revision = 1 WHERE id = 1 AND revision < 1;");

            var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            command.CommandText = "SELECT TRIGGER_NAME, ACTION_STATEMENT FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = DATABASE()";
            await using (var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                    existing.Add(reader.GetString(0), reader.GetString(1));
            }

            var expectedBody = BuildTriggerBody(revision);
            var normalizedExpected = NormalizeSql(expectedBody);
            var installed = false;

            foreach (var table in database.Model.GetEntityTypes().Select(static entity => entity.GetTableName()).OfType<string>().Distinct(StringComparer.Ordinal))
            {
                var tableName = sql.DelimitIdentifier(table);
                if (ShouldSkip(table))
                {
                    foreach (var action in new[] { "INSERT", "UPDATE", "DELETE" })
                    {
                        var name = TriggerName(table, action);
                        var guardName = name + "_guard";
                        if (existing.ContainsKey(name))
                        {
                            await ExecuteAsync(DropTriggerSql(name));
                            installed = true;
                        }
                        if (existing.ContainsKey(guardName))
                        {
                            await ExecuteAsync(DropTriggerSql(guardName));
                            installed = true;
                        }
                    }

                    continue;
                }

                foreach (var action in new[] { "INSERT", "UPDATE", "DELETE" })
                {
                    var name = TriggerName(table, action);
                    var guardName = name + "_guard";
                    var present = existing.TryGetValue(name, out var statement);
                    var hasGuard = existing.ContainsKey(guardName);
                    var matches = present && string.Equals(NormalizeSql(statement!), normalizedExpected, StringComparison.Ordinal);
                    if (matches && !hasGuard)
                        continue;

                    if (present || hasGuard)
                    {
                        // MySQL 触发器 DDL 会隐式提交；替换期间用表写锁与临时守卫触发器兜底并发写与进程中断。
                        await ExecuteAsync($"LOCK TABLES {tableName} WRITE, {revision} WRITE");
                        try
                        {
                            if (!matches)
                            {
                                if (!hasGuard)
                                    await ExecuteAsync(CreateTriggerSql(guardName, tableName, action, expectedBody));
                                if (present)
                                    await ExecuteAsync(DropTriggerSql(name));
                                await ExecuteAsync(CreateTriggerSql(name, tableName, action, expectedBody));
                            }

                            await ExecuteAsync(DropTriggerSql(guardName));
                        }
                        finally
                        {
                            command.CommandText = "UNLOCK TABLES";
                            await command.ExecuteObservedNonQueryAsync(CancellationToken.None);
                        }
                    }
                    else
                    {
                        await ExecuteAsync(CreateTriggerSql(name, tableName, action, expectedBody));
                    }

                    installed = true;
                }
            }

            if (installed)
            {
                await ExecuteAsync($"UPDATE {revision} SET revision = revision + 1 WHERE id = 1;");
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

    private static string CreateTriggerSql(string name, string tableName, string action, string body) => $"""
        CREATE TRIGGER `{name.Replace("`", "``", StringComparison.Ordinal)}` AFTER {action} ON {tableName}
        FOR EACH ROW
        {body}
        """;

    private static string BuildTriggerBody(string revision) => $"""
        BEGIN
            DECLARE cache_observing SMALLINT;
            SELECT observing INTO cache_observing FROM {revision} WHERE id = 1;
            IF cache_observing = 0 THEN
                SELECT observing INTO cache_observing FROM {revision} WHERE id = 1 FOR SHARE;
            END IF;
            IF cache_observing = 1 THEN
                UPDATE {revision} SET revision = revision + 1 WHERE id = 1 AND observing = 1;
            END IF;
        END
        """;

    internal static string TriggerName(string table, string action) =>
        "np_cache_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(table)))[..32] + "_" + action.ToLowerInvariant();

    private static string NormalizeSql(string text) => WhitespaceRegex().Replace(text, " ").Trim().TrimEnd(';').Trim();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
