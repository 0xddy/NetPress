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
        const string strictName = "__netpress_bump_public_output_revision";
        const string editName = "__netpress_bump_editorial_revision";
        var strictFunction = sql.DelimitIdentifier(strictName, schema);
        var editFunction = sql.DelimitIdentifier(editName, schema);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(schema)))[..24];
        var triggerName = $"np_public_output_{hash}";
        var trigger = sql.DelimitIdentifier(triggerName);
        var updateTrigger = sql.DelimitIdentifier(triggerName + "_edit");
        var insertTrigger = sql.DelimitIdentifier(triggerName + "_insert");
        var deleteTrigger = sql.DelimitIdentifier(triggerName + "_delete");

        await ExecuteAsync("SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('netpress:public-output:' || pg_catalog.current_schema())::bigint)");
        await ExecuteAsync($"""
            CREATE TABLE IF NOT EXISTS {revision} (
                id smallint NOT NULL PRIMARY KEY, revision bigint NOT NULL, observing smallint NOT NULL DEFAULT 0,
                editorial_base bigint NOT NULL DEFAULT 0, editorial_revision bigint NOT NULL DEFAULT 0,
                UNIQUE (id, observing));
            INSERT INTO {revision} (id, revision) VALUES (1, 1) ON CONFLICT (id) DO NOTHING;
            """);
        // 首次升级才取得 ALTER TABLE 的排他锁，已更新的站点仍可在插件启动时并发读写版本。
        command.CommandText = $"""
            SELECT count(*) FROM information_schema.columns WHERE table_schema = pg_catalog.current_schema()
                AND table_name = '{PublicOutputRevisionTables.Name}' AND column_name IN ('editorial_base', 'editorial_revision')
            """;
        if ((long)(await command.ExecuteObservedScalarAsync(cancellationToken))! < 2)
        {
            await ExecuteAsync($"""
                ALTER TABLE {revision} ADD COLUMN IF NOT EXISTS editorial_base bigint NOT NULL DEFAULT 0,
                    ADD COLUMN IF NOT EXISTS editorial_revision bigint NOT NULL DEFAULT 0
                """);
        }

        var existing = new Dictionary<(string Schema, string Table, string Trigger), string>();
        command.CommandText = """
            SELECT n.nspname, c.relname, t.tgname, p.proname
            FROM pg_catalog.pg_trigger t
            JOIN pg_catalog.pg_class c ON c.oid = t.tgrelid
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_catalog.pg_proc p ON p.oid = t.tgfoid
            WHERE t.tgname IN (@name, @name || '_edit', @name || '_insert', @name || '_delete') AND NOT t.tgisinternal
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "name";
        parameter.Value = triggerName;
        command.Parameters.Add(parameter);
        await using (var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                existing.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)), reader.GetString(3));
        }
        command.Parameters.Clear();

        var changes = new List<string>();
        var needsEditorial = false;
        foreach (var (table, tracked) in PublicOutputRevisionTables.Enumerate(database))
        {
            var tableSchema = table.Schema ?? schema;
            var name = sql.DelimitIdentifier(table.Name, tableSchema);
            existing.TryGetValue((tableSchema, table.Name, triggerName), out var function);
            existing.TryGetValue((tableSchema, table.Name, triggerName + "_edit"), out var updateFunction);
            var operationalColumns = PublicOutputRevisionTables.OperationalColumns(table.Name);
            if (!tracked)
            {
                if (function is not null || updateFunction is not null)
                {
                    changes.Add($"""
                        DROP TRIGGER IF EXISTS {trigger} ON {name};
                        DROP TRIGGER IF EXISTS {updateTrigger} ON {name};
                        """);
                }
                continue;
            }
            if (database is NetPressDbContext && table.Name == "contents")
            {
                if (updateFunction == editName && function == strictName)
                    continue;
                changes.Add($"""
                    DROP TRIGGER IF EXISTS {trigger} ON {name};
                    DROP TRIGGER IF EXISTS {updateTrigger} ON {name};
                    CREATE TRIGGER {trigger} AFTER INSERT OR DELETE OR TRUNCATE ON {name}
                        FOR EACH STATEMENT EXECUTE FUNCTION {strictFunction}();
                    CREATE TRIGGER {updateTrigger} AFTER UPDATE ON {name}
                        REFERENCING OLD TABLE AS np_old NEW TABLE AS np_new
                        FOR EACH STATEMENT EXECUTE FUNCTION {editFunction}('contents');
                    """);
                needsEditorial = true;
            }
            else if (database is NetPressDbContext && table.Name == PublicOutputRevisionTables.Documents)
            {
                if (function == strictName && updateFunction == strictName &&
                    existing.GetValueOrDefault((tableSchema, table.Name, triggerName + "_insert")) == strictName &&
                    existing.GetValueOrDefault((tableSchema, table.Name, triggerName + "_delete")) == strictName)
                {
                    continue;
                }
                changes.Add($"""
                    DROP TRIGGER IF EXISTS {trigger} ON {name};
                    DROP TRIGGER IF EXISTS {updateTrigger} ON {name};
                    DROP TRIGGER IF EXISTS {insertTrigger} ON {name};
                    DROP TRIGGER IF EXISTS {deleteTrigger} ON {name};
                    CREATE TRIGGER {trigger} AFTER TRUNCATE ON {name} FOR EACH STATEMENT EXECUTE FUNCTION {strictFunction}();
                    {DocumentTrigger(insertTrigger, "INSERT")}
                    {DocumentTrigger(updateTrigger, "UPDATE")}
                    {DocumentTrigger(deleteTrigger, "DELETE")}
                    """);

                string DocumentTrigger(string identifier, string action)
                {
                    var condition = PublicOutputRevisionTables.DocumentChangeCondition(action,
                        (row, column, value) => $"{row}.{sql.DelimitIdentifier(column)} COLLATE \"C\" = '{value}'");
                    return $"CREATE TRIGGER {identifier} AFTER {action} ON {name} FOR EACH ROW WHEN ({condition}) EXECUTE FUNCTION {strictFunction}();";
                }
            }
            else if (operationalColumns.Count > 0)
            {
                if (function == strictName && updateFunction == strictName)
                    continue;
                var ignoredColumns = "ARRAY['" + string.Join("','", operationalColumns) + "']";
                changes.Add($"""
                    DROP TRIGGER IF EXISTS {trigger} ON {name};
                    DROP TRIGGER IF EXISTS {updateTrigger} ON {name};
                    CREATE TRIGGER {trigger} AFTER INSERT OR DELETE OR TRUNCATE ON {name}
                        FOR EACH STATEMENT EXECUTE FUNCTION {strictFunction}();
                    CREATE TRIGGER {updateTrigger} AFTER UPDATE ON {name} FOR EACH ROW
                        WHEN (((pg_catalog.to_jsonb(OLD) - {ignoredColumns})::text COLLATE "C")
                            IS DISTINCT FROM ((pg_catalog.to_jsonb(NEW) - {ignoredColumns})::text COLLATE "C"))
                        EXECUTE FUNCTION {strictFunction}();
                    """);
            }
            else
            {
                var history = database is NetPressDbContext && table.Name == "content_revisions";
                if (function == (history ? editName : strictName))
                    continue;
                var target = history ? editFunction : strictFunction;
                changes.Add($"""
                    DROP TRIGGER IF EXISTS {trigger} ON {name};
                    CREATE TRIGGER {trigger} AFTER INSERT OR UPDATE OR DELETE OR TRUNCATE ON {name}
                        FOR EACH STATEMENT EXECUTE FUNCTION {target}();
                    """);
                needsEditorial |= history;
            }
        }

        if (changes.Count > 0)
        {
            var strict = $"UPDATE {revision} SET revision = revision + 1 WHERE id = 1 AND observing = 1;";
            await DefineAsync(strictFunction, strict);
            if (needsEditorial)
            {
                // 新旧转换表属于同一条语句。未配对、撤回、保护或任一非编辑列改变，整条语句按严格写处理。
                var edit = $"UPDATE {revision} SET {PublicOutputRevisionTables.EditorialAssignments} WHERE id = 1 AND observing = 1;";
                const string ignored = "ARRAY['title','body','excerpt','version','updated_at']";
                await DefineAsync(editFunction, $"""
                    IF TG_NARGS = 0 THEN
                        IF TG_OP = 'TRUNCATE' THEN {strict} ELSE {edit} END IF;
                    ELSIF EXISTS (
                        SELECT FROM np_old o FULL JOIN np_new n USING (id)
                        WHERE o.id IS NULL OR n.id IS NULL OR o.status COLLATE "C" IS DISTINCT FROM 'published'
                            OR n.status COLLATE "C" IS DISTINCT FROM 'published' OR o.password IS NOT NULL OR n.password IS NOT NULL
                            OR ((to_jsonb(o) - {ignored})::text COLLATE "C") IS DISTINCT FROM ((to_jsonb(n) - {ignored})::text COLLATE "C")) THEN
                        {strict}
                    ELSE {edit}
                    END IF;
                    """);
            }
            foreach (var change in changes)
                await ExecuteAsync(change);
            await ExecuteAsync($"UPDATE {revision} SET revision = revision + 1 WHERE id = 1;");
        }
        await transaction.CommitAsync(cancellationToken);

        Task<int> DefineAsync(string function, string bump)
        {
            // 首次激活与未观察的写事务互斥；已激活时普通写只竞争版本行。
            var body = $"""
                DECLARE cache_observing smallint;
                BEGIN
                    SELECT observing INTO cache_observing FROM {revision} WHERE id = 1;
                    IF cache_observing = 0 THEN
                        SELECT observing INTO cache_observing FROM {revision} WHERE id = 1 FOR KEY SHARE;
                    END IF;
                    IF cache_observing = 1 THEN {bump} END IF;
                    RETURN NULL;
                END;
                """.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal);
            return ExecuteAsync($"CREATE OR REPLACE FUNCTION {function}() RETURNS pg_catalog.trigger LANGUAGE plpgsql SET search_path = pg_catalog AS E'{body}'");
        }
    }
}
