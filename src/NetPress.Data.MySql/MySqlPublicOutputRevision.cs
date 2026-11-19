using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Diagnostics;

namespace NetPress.Data.MySql;

/// <summary>使用独立的 InnoDB 版本表跟踪公开输出，沿用迁移期间的 MySQL 命名锁。</summary>
internal static class MySqlPublicOutputRevision
{
    private static readonly string[] Actions = ["INSERT", "UPDATE", "DELETE"];

    internal static async Task EnsureAsync(DbContext database, CancellationToken cancellationToken)
    {
        var sql = database.GetService<ISqlGenerationHelper>();
        var revision = sql.DelimitIdentifier(PublicOutputRevisionTables.Name);
        await database.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = database.Database.GetDbConnection().CreateCommand();

            Task<int> ExecuteAsync(string text)
            {
                command.CommandText = text;
                return command.ExecuteObservedNonQueryAsync(cancellationToken);
            }

            await ExecuteAsync($"""
                CREATE TABLE IF NOT EXISTS {revision} (
                    id TINYINT NOT NULL PRIMARY KEY, revision BIGINT NOT NULL, observing SMALLINT NOT NULL DEFAULT 0) ENGINE=InnoDB;
                INSERT IGNORE INTO {revision} (id, revision) VALUES (1, 1);
                """);

            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            command.CommandText = "SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = DATABASE()";
            await using (var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                    existing.Add(reader.GetString(0));
            }

            var installed = false;
            foreach (var table in PublicOutputRevisionTables.Tracked(database))
            {
                var tableName = sql.DelimitIdentifier(table.Name);
                var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(table.Name)))[..32];
                foreach (var action in Actions)
                {
                    var triggerName = $"np_public_{hash}_{action.ToLowerInvariant()}";
                    if (!existing.Add(triggerName))
                        continue;
                    var trigger = sql.DelimitIdentifier(triggerName);
                    // 已有的全写触发器先取得其版本行锁。休眠分支共享公开版本行，让首次激活等待在途写提交。
                    await ExecuteAsync($"""
                        CREATE TRIGGER {trigger} AFTER {action} ON {tableName}
                        FOR EACH ROW
                        BEGIN
                            DECLARE cache_observing SMALLINT;
                            SELECT observing INTO cache_observing FROM {revision} WHERE id = 1;
                            IF cache_observing = 0 THEN
                                SELECT observing INTO cache_observing FROM {revision} WHERE id = 1 FOR SHARE;
                            END IF;
                            IF cache_observing = 1 THEN
                                UPDATE {revision} SET revision = revision + 1 WHERE id = 1 AND observing = 1;
                            END IF;
                        END;
                        """);
                    installed = true;
                }
            }

            if (installed)
                await ExecuteAsync($"UPDATE {revision} SET revision = revision + 1 WHERE id = 1;");
        }
        finally
        {
            await database.Database.CloseConnectionAsync();
        }
    }
}
