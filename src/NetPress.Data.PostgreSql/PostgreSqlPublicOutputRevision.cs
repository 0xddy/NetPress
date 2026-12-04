using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Diagnostics;

namespace NetPress.Data.PostgreSql;

/// <summary>在 PostgreSQL 默认架构初始化公开输出版本表，并在有新迁移落地时推进严格版本。</summary>
internal static class PostgreSqlPublicOutputRevision
{
    internal static async Task EnsureAsync(DbContext database, bool hadPendingMigrations, CancellationToken cancellationToken)
    {
        var sql = database.GetService<ISqlGenerationHelper>();

        // 快路径：无待执行迁移且版本表已就绪时零 DDL、零咨询锁。
        if (!hadPendingMigrations && await IsReadyAsync(database, sql, cancellationToken))
        {
            return;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();

        command.CommandText = "SELECT pg_catalog.current_schema()::text";
        var schema = (string?)await command.ExecuteObservedScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("安装公开输出版本需要有效的 PostgreSQL 默认架构。");

        var revision = sql.DelimitIdentifier(PublicOutputRevisionTables.Name, schema);
        command.CommandText = "SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('netpress:public-output:' || pg_catalog.current_schema())::bigint)";
        await command.ExecuteObservedNonQueryAsync(cancellationToken);

        var existed = await TableExistsAsync(command, schema, cancellationToken);
        command.CommandText = $"""
            CREATE TABLE IF NOT EXISTS {revision} (
                id smallint NOT NULL PRIMARY KEY,
                revision bigint NOT NULL,
                last_strict_revision bigint NOT NULL);
            INSERT INTO {revision} (id, revision, last_strict_revision) VALUES (1, 1, 1) ON CONFLICT (id) DO NOTHING;
            """;
        await command.ExecuteObservedNonQueryAsync(cancellationToken);

        if (hadPendingMigrations && existed && PublicOutputRevisionTables.Enumerate(database).Any(static item => item.Tracked))
        {
            command.CommandText = $"UPDATE {revision} SET last_strict_revision = revision + 1, revision = revision + 1 WHERE id = 1;";
            await command.ExecuteObservedNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task<bool> IsReadyAsync(DbContext database, ISqlGenerationHelper sql, CancellationToken cancellationToken)
    {
        var shouldClose = database.Database.GetDbConnection().State != ConnectionState.Open;
        if (shouldClose)
            await database.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = database.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT pg_catalog.current_schema()::text";
            if (await command.ExecuteObservedScalarAsync(cancellationToken) is not string schema)
                return false;

            if (!await TableExistsAsync(command, schema, cancellationToken))
                return false;

            command.CommandText = $"SELECT last_strict_revision FROM {sql.DelimitIdentifier(PublicOutputRevisionTables.Name, schema)} WHERE id = 1";
            var raw = await command.ExecuteObservedScalarAsync(cancellationToken);
            return raw is not null and not DBNull && Convert.ToInt64(raw, CultureInfo.InvariantCulture) > 0;
        }
        finally
        {
            if (shouldClose)
                await database.Database.CloseConnectionAsync();
        }
    }

    private static async Task<bool> TableExistsAsync(DbCommand command, string schema, CancellationToken cancellationToken)
    {
        command.CommandText = "SELECT 1 FROM information_schema.tables WHERE table_schema = @schema AND table_name = @table LIMIT 1";
        command.Parameters.Clear();
        var s = command.CreateParameter();
        s.ParameterName = "schema";
        s.Value = schema;
        command.Parameters.Add(s);
        var t = command.CreateParameter();
        t.ParameterName = "table";
        t.Value = PublicOutputRevisionTables.Name;
        command.Parameters.Add(t);
        var result = await command.ExecuteObservedScalarAsync(cancellationToken);
        command.Parameters.Clear();
        return result is not null and not DBNull;
    }
}
