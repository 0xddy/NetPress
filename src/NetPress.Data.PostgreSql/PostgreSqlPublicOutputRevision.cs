using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Diagnostics;

namespace NetPress.Data.PostgreSql;

/// <summary>在 PostgreSQL 事务内按语句跟踪核心和插件表的公开输出版本。</summary>
internal static class PostgreSqlPublicOutputRevision
{
    internal static async Task EnsureAsync(DbContext database, CancellationToken cancellationToken)
    {
        var sql = database.GetService<ISqlGenerationHelper>();
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();

        Task<int> ExecuteAsync(string text)
        {
            command.CommandText = text;
            return command.ExecuteObservedNonQueryAsync(cancellationToken);
        }

        command.CommandText = "SELECT pg_catalog.current_schema()::text";
        var schema = (string?)await command.ExecuteObservedScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("安装公开输出版本需要有效的 PostgreSQL 默认架构。");
        var revision = sql.DelimitIdentifier(PublicOutputRevisionTables.Name, schema);
        var function = sql.DelimitIdentifier("__netpress_bump_public_output_revision", schema);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(schema)))[..24];
        var triggerName = $"np_public_output_{hash}";
        var trigger = sql.DelimitIdentifier(triggerName);

        // 核心和插件的 EF 迁移历史彼此独立，此锁串行化同一架构的版本装配。
        await ExecuteAsync("SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('netpress:public-output:' || pg_catalog.current_schema())::bigint)");
        await ExecuteAsync($"""
            CREATE TABLE IF NOT EXISTS {revision} (
                id smallint NOT NULL PRIMARY KEY, revision bigint NOT NULL, observing smallint NOT NULL DEFAULT 0,
                UNIQUE (id, observing));
            INSERT INTO {revision} (id, revision) VALUES (1, 1) ON CONFLICT (id) DO NOTHING;
            """);

        var existing = new HashSet<(string Schema, string Table)>();
        command.CommandText = """
            SELECT n.nspname, c.relname
            FROM pg_catalog.pg_trigger t
            JOIN pg_catalog.pg_class c ON c.oid = t.tgrelid
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE t.tgname = @name AND NOT t.tgisinternal
            """;
        var triggerParameter = command.CreateParameter();
        triggerParameter.ParameterName = "name";
        triggerParameter.Value = triggerName;
        command.Parameters.Add(triggerParameter);
        await using (var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                existing.Add((reader.GetString(0), reader.GetString(1)));
        }
        command.Parameters.Clear();

        var missing = PublicOutputRevisionTables.Tracked(database)
            .Select(table => (Schema: table.Schema ?? schema, Table: table.Name))
            .Where(table => !existing.Contains(table)).ToArray();
        if (missing.Length > 0)
        {
            // 函数绑定到当前站点的版本表，即使写入者改变了 search_path。
            // KEY SHARE 等待改变唯一键的首次激活，普通版本更新可与共享锁共存，避免排队写互相升级。
            var body = $"""
                DECLARE cache_observing smallint;
                BEGIN
                    SELECT observing INTO cache_observing FROM {revision} WHERE id = 1;
                    IF cache_observing = 0 THEN
                        SELECT observing INTO cache_observing FROM {revision} WHERE id = 1 FOR KEY SHARE;
                    END IF;
                    IF cache_observing = 1 THEN
                        UPDATE {revision} SET revision = revision + 1 WHERE id = 1 AND observing = 1;
                    END IF;
                    RETURN NULL;
                END;
                """
                .Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal);
            await ExecuteAsync($"""
                CREATE OR REPLACE FUNCTION {function}() RETURNS pg_catalog.trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS E'{body}';
                """);
            foreach (var table in missing)
            {
                var name = sql.DelimitIdentifier(table.Table, table.Schema);
                await ExecuteAsync($"""
                    CREATE TRIGGER {trigger} AFTER INSERT OR UPDATE OR DELETE OR TRUNCATE ON {name}
                    FOR EACH STATEMENT EXECUTE FUNCTION {function}();
                    """);
            }
            await ExecuteAsync($"UPDATE {revision} SET revision = revision + 1 WHERE id = 1;");
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
