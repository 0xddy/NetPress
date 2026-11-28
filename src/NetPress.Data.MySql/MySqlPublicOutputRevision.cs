using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Diagnostics;

namespace NetPress.Data.MySql;

/// <summary>使用独立的 InnoDB 版本表跟踪公开输出，沿用迁移期间的 MySQL 命名锁。</summary>
internal static partial class MySqlPublicOutputRevision
{
    private static readonly string[] Actions = ["INSERT", "UPDATE", "DELETE"];
    private static readonly string[] EditorialColumns = ["editorial_base", "editorial_revision"];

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

            async Task<List<string>> ColumnsAsync(string table)
            {
                var names = new List<string>();
                command.CommandText = "SELECT COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table";
                var name = command.CreateParameter();
                name.ParameterName = "table";
                name.Value = table;
                command.Parameters.Add(name);
                await using var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    names.Add(reader.GetString(0));
                command.Parameters.Clear();
                return names;
            }

            await ExecuteAsync($"""
                CREATE TABLE IF NOT EXISTS {revision} (
                    id TINYINT NOT NULL PRIMARY KEY, revision BIGINT NOT NULL, observing SMALLINT NOT NULL DEFAULT 0,
                    editorial_base BIGINT NOT NULL DEFAULT 0, editorial_revision BIGINT NOT NULL DEFAULT 0) ENGINE=InnoDB;
                INSERT IGNORE INTO {revision} (id, revision) VALUES (1, 1);
                """);
            var columns = await ColumnsAsync(PublicOutputRevisionTables.Name);
            var added = EditorialColumns.Except(columns, StringComparer.Ordinal)
                .Select(static field => $"ADD COLUMN {field} BIGINT NOT NULL DEFAULT 0").ToArray();
            if (added.Length > 0)
                await ExecuteAsync($"ALTER TABLE {revision} {string.Join(", ", added)}");

            var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            command.CommandText = "SELECT TRIGGER_NAME, ACTION_STATEMENT FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = DATABASE()";
            await using (var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                    existing.Add(reader.GetString(0), reader.GetString(1));
            }

            var installed = false;
            var strict = $"UPDATE {revision} SET revision = revision + 1 WHERE id = 1 AND observing = 1;";
            var editorial = $"UPDATE {revision} SET {PublicOutputRevisionTables.EditorialAssignments} WHERE id = 1 AND observing = 1;";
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
                    // MySQL 的普通文本列常忽略大小写和尾随空格，路由、权限及 JSON 值必须精确比较。
                    editable = "CAST(OLD.status AS BINARY) = 'published' AND OLD.password IS NULL AND " +
                        string.Join(" AND ", compared.Select(column => $"CAST(OLD.{column} AS BINARY) <=> CAST(NEW.{column} AS BINARY)"));
                }
                else if (operationalColumns.Count > 0)
                {
                    var compared = (await ColumnsAsync(table.Name)).Except(operationalColumns, StringComparer.Ordinal)
                        .Order(StringComparer.Ordinal).Select(sql.DelimitIdentifier).ToArray();
                    if (compared.Length == 0)
                        skipUpdate = true;
                    else
                        publicColumnsChanged = string.Join(" OR ", compared.Select(column => $"NOT (CAST(OLD.{column} AS BINARY) <=> CAST(NEW.{column} AS BINARY))"));
                }
                foreach (var action in Actions)
                {
                    var triggerName = $"np_public_{hash}_{action.ToLowerInvariant()}";
                    var guardName = triggerName + "_guard";
                    var trigger = sql.DelimitIdentifier(triggerName);
                    var guard = sql.DelimitIdentifier(guardName);
                    var present = existing.TryGetValue(triggerName, out var definition);
                    var hasGuard = existing.ContainsKey(guardName);
                    if (!tracked || (action == "UPDATE" && skipUpdate))
                    {
                        if (present || hasGuard)
                        {
                            await ExecuteAsync($"DROP TRIGGER IF EXISTS {trigger}");
                            await ExecuteAsync($"DROP TRIGGER IF EXISTS {guard}");
                            installed = true;
                        }
                        continue;
                    }
                    var condition = database is NetPressDbContext && table.Name == PublicOutputRevisionTables.Documents
                        ? PublicOutputRevisionTables.DocumentChangeCondition(action, (row, column, value) => $"CAST({row}.{sql.DelimitIdentifier(column)} AS BINARY) = '{value}'")
                        : database is NetPressDbContext && table.Name == PublicOutputRevisionTables.Comments
                            ? PublicOutputRevisionTables.CommentChangeCondition(action, (row, column, value) => $"CAST({row}.{sql.DelimitIdentifier(column)} AS BINARY) = '{value}'")
                            : action == "UPDATE" ? publicColumnsChanged : null;
                    var bump = action == "UPDATE" && editable is not null ? $"IF {editable} THEN {editorial} ELSE {strict} END IF;"
                        : condition is not null ? $"IF {condition} THEN {strict} END IF;"
                        : database is NetPressDbContext && table.Name == "content_revisions" ? editorial : strict;
                    var expectedBody = BuildTriggerBody(revision, bump);
                    var matches = present && string.Equals(NormalizeSql(definition!), NormalizeSql(expectedBody), StringComparison.Ordinal);
                    if (matches && !hasGuard)
                        continue;
                    if (present || hasGuard)
                    {
                        // MySQL 的触发器 DDL 会隐式提交。写锁覆盖替换全程，临时严格触发器也覆盖迁移进程中断后的空档。
                        await ExecuteAsync($"LOCK TABLES {tableName} WRITE, {revision} WRITE");
                        try
                        {
                            if (!matches)
                            {
                                if (!hasGuard)
                                    await CreateTriggerAsync(guard, strict);
                                if (present)
                                    await ExecuteAsync($"DROP TRIGGER {trigger}");
                                await CreateTriggerAsync(trigger, bump);
                            }
                            await ExecuteAsync($"DROP TRIGGER {guard}");
                        }
                        finally
                        {
                            command.CommandText = "UNLOCK TABLES";
                            await command.ExecuteObservedNonQueryAsync(CancellationToken.None);
                        }
                    }
                    else
                    {
                        await CreateTriggerAsync(trigger, bump);
                    }
                    installed = true;

                    Task<int> CreateTriggerAsync(string name, string update) => ExecuteAsync($"""
                        CREATE TRIGGER {name} AFTER {action} ON {tableName}
                        FOR EACH ROW
                        {BuildTriggerBody(revision, update)}
                        """);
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

    private static string BuildTriggerBody(string revision, string update) => $"""
        BEGIN
            DECLARE cache_observing SMALLINT;
            SELECT observing INTO cache_observing FROM {revision} WHERE id = 1;
            IF cache_observing = 0 THEN
                SELECT observing INTO cache_observing FROM {revision} WHERE id = 1 FOR SHARE;
            END IF;
            IF cache_observing = 1 THEN
                {update}
            END IF;
        END
        """;

    private static string NormalizeSql(string text) => WhitespaceRegex().Replace(text, " ").Trim().TrimEnd(';').Trim();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
