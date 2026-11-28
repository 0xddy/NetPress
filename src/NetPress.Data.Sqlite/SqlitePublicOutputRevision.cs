using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Diagnostics;

namespace NetPress.Data.Sqlite;

/// <summary>在 SQLite 主库为核心和插件表安装事务内的公开输出版本跟踪。</summary>
internal static partial class SqlitePublicOutputRevision
{
    private static readonly string[] Actions = ["INSERT", "UPDATE", "DELETE"];
    private static readonly string[] EditorialColumns = ["editorial_base", "editorial_revision"];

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

        async Task<List<string>> ColumnsAsync(string table)
        {
            var names = new List<string>();
            command.CommandText = $"PRAGMA main.table_xinfo({sql.DelimitIdentifier(table)})";
            await using var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                names.Add(reader.GetString(1));
            return names;
        }

        await ExecuteAsync($"""
            CREATE TABLE IF NOT EXISTS main.{revision} (
                id INTEGER NOT NULL PRIMARY KEY, revision INTEGER NOT NULL, observing INTEGER NOT NULL DEFAULT 0,
                editorial_base BIGINT NOT NULL DEFAULT 0, editorial_revision BIGINT NOT NULL DEFAULT 0);
            INSERT INTO main.{revision} (id, revision) VALUES (1, 1) ON CONFLICT (id) DO NOTHING;
            """);
        var columns = await ColumnsAsync(PublicOutputRevisionTables.Name);
        foreach (var field in EditorialColumns.Except(columns, StringComparer.Ordinal))
            await ExecuteAsync($"ALTER TABLE main.{revision} ADD COLUMN {field} BIGINT NOT NULL DEFAULT 0");

        var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        command.CommandText = "SELECT name, sql FROM main.sqlite_master WHERE type = 'trigger'";
        await using (var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                existing.Add(reader.GetString(0), reader.GetString(1));
        }

        var installed = false;
        foreach (var (table, tracked) in PublicOutputRevisionTables.Enumerate(database))
        {
            var tableName = sql.DelimitIdentifier(table.Name);
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(table.Name)))[..32];
            string? editable = null;
            string? publicColumnsChanged = null;
            var skipUpdate = false;
            var operationalColumns = PublicOutputRevisionTables.OperationalColumns(table);
            if (database is NetPressDbContext && table.Name == "contents")
            {
                var compared = PublicOutputRevisionTables.StrictContentColumns(await ColumnsAsync(table.Name)).Select(sql.DelimitIdentifier);
                editable = "OLD.status COLLATE BINARY = 'published' AND OLD.password IS NULL AND " +
                    string.Join(" AND ", compared.Select(column => $"OLD.{column} COLLATE BINARY IS NEW.{column}"));
            }
            else if (operationalColumns.Count > 0)
            {
                var compared = (await ColumnsAsync(table.Name)).Except(operationalColumns, StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal).Select(sql.DelimitIdentifier).ToArray();
                if (compared.Length == 0)
                    skipUpdate = true;
                else
                    publicColumnsChanged = string.Join(" OR ", compared.Select(column => $"OLD.{column} COLLATE BINARY IS NOT NEW.{column}"));
            }
            foreach (var action in Actions)
            {
                var triggerName = $"np_public_{hash}_{action.ToLowerInvariant()}";
                var trigger = sql.DelimitIdentifier(triggerName);
                if (!tracked || (action == "UPDATE" && skipUpdate))
                {
                    if (existing.ContainsKey(triggerName))
                    {
                        await ExecuteAsync($"DROP TRIGGER main.{trigger}");
                        installed = true;
                    }
                    continue;
                }
                var assignments = "revision = revision + 1";
                if (action == "UPDATE" && editable is not null)
                {
                    assignments = $"""
                        editorial_base = CASE WHEN ({editable}) AND editorial_revision <> revision THEN revision ELSE editorial_base END,
                        editorial_revision = CASE WHEN ({editable}) THEN revision + 1 ELSE editorial_revision END, revision = revision + 1
                        """;
                }
                else if (database is NetPressDbContext && table.Name == "content_revisions")
                {
                    assignments = PublicOutputRevisionTables.EditorialAssignments;
                }
                var condition = database is NetPressDbContext && table.Name == PublicOutputRevisionTables.Documents
                    ? PublicOutputRevisionTables.DocumentChangeCondition(action, (row, column, value) => $"{row}.{sql.DelimitIdentifier(column)} COLLATE BINARY = '{value}'")
                    : database is NetPressDbContext && table.Name == PublicOutputRevisionTables.Comments
                        ? PublicOutputRevisionTables.CommentChangeCondition(action, (row, column, value) => $"{row}.{sql.DelimitIdentifier(column)} COLLATE BINARY = '{value}'")
                        : action == "UPDATE" ? publicColumnsChanged : null;
                var guard = condition is null ? "" : $" AND ({condition})";
                var update = $"SET {assignments} WHERE id = 1 AND observing = 1{guard};";
                var expectedBody = $"BEGIN UPDATE {revision} {update} END";
                if (existing.TryGetValue(triggerName, out var definition)
                    && NormalizeSql(definition).EndsWith(NormalizeSql(expectedBody), StringComparison.Ordinal))
                {
                    continue;
                }
                // SQLite 的触发器体内禁止限定目标表名，替换与一次严格版本推进在同一迁移事务提交。
                await ExecuteAsync($"""
                    DROP TRIGGER IF EXISTS main.{trigger};
                    CREATE TRIGGER main.{trigger} AFTER {action} ON {tableName}
                    BEGIN
                        UPDATE {revision} {update}
                    END;
                    """);
                installed = true;
            }
        }

        if (installed)
            await ExecuteAsync($"UPDATE main.{revision} SET revision = revision + 1 WHERE id = 1;");
        await transaction.CommitAsync(cancellationToken);
    }

    private static string NormalizeSql(string text) => WhitespaceRegex().Replace(text, " ").Trim().TrimEnd(';').Trim();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
