using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Diagnostics;

namespace NetPress.Data.MySql;

/// <summary>在 MySQL 初始化公开输出与通用缓存版本表，并在有新迁移落地时推进版本。</summary>
internal static class MySqlPublicOutputRevision
{
    internal static async Task EnsureAsync(DbContext database, bool hadPendingMigrations, CancellationToken cancellationToken)
    {
        var sql = database.GetService<ISqlGenerationHelper>();
        var publicTable = sql.DelimitIdentifier(PublicOutputRevisionTables.Name);
        var genericTable = sql.DelimitIdentifier(PublicOutputRevisionTables.GenericCacheName);

        var shouldClose = database.Database.GetDbConnection().State != ConnectionState.Open;
        if (shouldClose)
            await database.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = database.Database.GetDbConnection().CreateCommand();

            var publicExisted = await TableExistsAsync(command, PublicOutputRevisionTables.Name, cancellationToken);
            var genericExisted = await TableExistsAsync(command, PublicOutputRevisionTables.GenericCacheName, cancellationToken);

            // 快路径：两张表已就绪且无待执行迁移时零 DDL、零写操作。
            if (!hadPendingMigrations
                && publicExisted
                && genericExisted
                && await HasValidPositiveVersionAsync(command, publicTable, "last_strict_revision", cancellationToken)
                && await HasValidPositiveVersionAsync(command, genericTable, "revision", cancellationToken))
            {
                return;
            }

            if (!publicExisted)
            {
                command.CommandText = $"""
                    CREATE TABLE IF NOT EXISTS {publicTable} (
                        id TINYINT NOT NULL PRIMARY KEY,
                        revision BIGINT NOT NULL,
                        last_strict_revision BIGINT NOT NULL) ENGINE=InnoDB;
                    """;
                await command.ExecuteObservedNonQueryAsync(cancellationToken);
            }

            if (!genericExisted)
            {
                command.CommandText = $"""
                    CREATE TABLE IF NOT EXISTS {genericTable} (
                        id TINYINT NOT NULL PRIMARY KEY,
                        revision BIGINT NOT NULL) ENGINE=InnoDB;
                    """;
                await command.ExecuteObservedNonQueryAsync(cancellationToken);
            }

            await using var tx = await database.Database.GetDbConnection().BeginTransactionAsync(cancellationToken);
            command.Transaction = tx;

            command.CommandText = $"INSERT IGNORE INTO {publicTable} (id, revision, last_strict_revision) VALUES (1, 1, 1);";
            await command.ExecuteObservedNonQueryAsync(cancellationToken);

            command.CommandText = $"INSERT IGNORE INTO {genericTable} (id, revision) VALUES (1, 1);";
            await command.ExecuteObservedNonQueryAsync(cancellationToken);

            var needsPublicBump = hadPendingMigrations && publicExisted && PublicOutputRevisionTables.Enumerate(database).Any(static item => item.Tracked);
            var needsGenericBump = hadPendingMigrations && genericExisted && database.Model.GetRelationalModel().Tables.Any(static table => PublicOutputRevisionTables.IsGenericCacheTracked(table.Name));

            // 固定先公开表后通用表，与运行时锁序保持一致。
            if (needsPublicBump)
            {
                command.CommandText = $"UPDATE {publicTable} SET last_strict_revision = revision + 1, revision = revision + 1 WHERE id = 1;";
                await command.ExecuteObservedNonQueryAsync(cancellationToken);
            }

            if (needsGenericBump)
            {
                command.CommandText = $"UPDATE {genericTable} SET revision = revision + 1 WHERE id = 1;";
                await command.ExecuteObservedNonQueryAsync(cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);
        }
        finally
        {
            if (shouldClose)
                await database.Database.CloseConnectionAsync();
        }
    }

    private static async Task<bool> TableExistsAsync(DbCommand command, string tableName, CancellationToken cancellationToken)
    {
        command.CommandText = "SELECT 1 FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table LIMIT 1";
        command.Parameters.Clear();
        var parameter = command.CreateParameter();
        parameter.ParameterName = "table";
        parameter.Value = tableName;
        command.Parameters.Add(parameter);
        var result = await command.ExecuteObservedScalarAsync(cancellationToken);
        command.Parameters.Clear();
        return result is not null and not DBNull;
    }

    private static async Task<bool> HasValidPositiveVersionAsync(DbCommand command, string delimitedTable, string column, CancellationToken cancellationToken)
    {
        command.CommandText = $"SELECT {column} FROM {delimitedTable} WHERE id = 1";
        var raw = await command.ExecuteObservedScalarAsync(cancellationToken);
        return raw is not null and not DBNull && Convert.ToInt64(raw, CultureInfo.InvariantCulture) > 0;
    }
}
