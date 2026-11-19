using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Diagnostics;

namespace NetPress.Data.Sqlite;

/// <summary>在 SQLite 主库为核心和插件表安装事务内的公开输出版本跟踪。</summary>
internal static class SqlitePublicOutputRevision
{
    private static readonly string[] Actions = ["INSERT", "UPDATE", "DELETE"];

    internal static async Task EnsureAsync(DbContext database, CancellationToken cancellationToken)
    {
        var sql = database.GetService<ISqlGenerationHelper>();
        var revision = sql.DelimitIdentifier(PublicOutputRevisionTables.Name);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();

        Task<int> ExecuteAsync(string text)
        {
            command.CommandText = text;
            return command.ExecuteObservedNonQueryAsync(cancellationToken);
        }

        await ExecuteAsync($"""
            CREATE TABLE IF NOT EXISTS main.{revision} (
                id INTEGER NOT NULL PRIMARY KEY, revision INTEGER NOT NULL, observing INTEGER NOT NULL DEFAULT 0);
            INSERT INTO main.{revision} (id, revision) VALUES (1, 1) ON CONFLICT (id) DO NOTHING;
            """);

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        command.CommandText = "SELECT name FROM main.sqlite_master WHERE type = 'trigger'";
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
                // SQLite 的持久触发器体内禁止限定目标表名，且只能写本触发器所在数据库。
                await ExecuteAsync($"""
                    CREATE TRIGGER main.{trigger} AFTER {action} ON {tableName}
                    BEGIN
                        UPDATE {revision} SET revision = revision + 1 WHERE id = 1 AND observing = 1;
                    END;
                    """);
                installed = true;
            }
        }

        if (installed)
            await ExecuteAsync($"UPDATE main.{revision} SET revision = revision + 1 WHERE id = 1;");
        await transaction.CommitAsync(cancellationToken);
    }
}
