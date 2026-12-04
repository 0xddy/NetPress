using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Diagnostics;

namespace NetPress.Data.Sqlite;

/// <summary>在 SQLite 主库初始化公开输出版本表，并在有新迁移落地时推进严格版本。</summary>
internal static class SqlitePublicOutputRevision
{
    internal static async Task EnsureAsync(DbContext database, bool hadPendingMigrations, CancellationToken cancellationToken)
    {
        var sql = database.GetService<ISqlGenerationHelper>();
        var revision = sql.DelimitIdentifier(PublicOutputRevisionTables.Name);

        // 快路径：无待执行迁移且版本表已就绪时零 DDL、零写锁。
        if (!hadPendingMigrations && await IsReadyAsync(database, revision, cancellationToken))
        {
            return;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();

        var existed = await TableExistsAsync(command, cancellationToken);
        command.CommandText = $"""
            CREATE TABLE IF NOT EXISTS main.{revision} (
                id INTEGER NOT NULL PRIMARY KEY,
                revision INTEGER NOT NULL,
                last_strict_revision INTEGER NOT NULL);
            INSERT INTO main.{revision} (id, revision, last_strict_revision) VALUES (1, 1, 1) ON CONFLICT (id) DO NOTHING;
            """;
        await command.ExecuteObservedNonQueryAsync(cancellationToken);

        if (hadPendingMigrations && existed && PublicOutputRevisionTables.Enumerate(database).Any(static item => item.Tracked))
        {
            command.CommandText = $"UPDATE main.{revision} SET last_strict_revision = revision + 1, revision = revision + 1 WHERE id = 1;";
            await command.ExecuteObservedNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task<bool> IsReadyAsync(DbContext database, string delimitedRevision, CancellationToken cancellationToken)
    {
        var shouldClose = database.Database.GetDbConnection().State != ConnectionState.Open;
        if (shouldClose)
            await database.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = database.Database.GetDbConnection().CreateCommand();
            if (!await TableExistsAsync(command, cancellationToken))
                return false;

            command.CommandText = $"SELECT last_strict_revision FROM main.{delimitedRevision} WHERE id = 1";
            var raw = await command.ExecuteObservedScalarAsync(cancellationToken);
            return raw is not null and not DBNull && Convert.ToInt64(raw, CultureInfo.InvariantCulture) > 0;
        }
        finally
        {
            if (shouldClose)
                await database.Database.CloseConnectionAsync();
        }
    }

    private static async Task<bool> TableExistsAsync(System.Data.Common.DbCommand command, CancellationToken cancellationToken)
    {
        command.CommandText = $"SELECT 1 FROM main.sqlite_master WHERE type = 'table' AND name = '{PublicOutputRevisionTables.Name}' LIMIT 1";
        return await command.ExecuteObservedScalarAsync(cancellationToken) is not null and not DBNull;
    }
}
