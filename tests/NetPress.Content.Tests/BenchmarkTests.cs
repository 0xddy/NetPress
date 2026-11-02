using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Data.PostgreSql;
using NetPress.Data.Sqlite;
using NetPress.Modules.Posts;
using Testcontainers.PostgreSql;

namespace NetPress.Contents.Tests;

/// <summary>同一数据与负载的 SQLite / PostgreSQL 十万条基准。显式开启；小样只验证链路，不替代正式门禁。</summary>
public sealed class BenchmarkTests(ITestOutputHelper output)
{
    private const int Rows = 100_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 十万条内容的查询基准()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("NETPRESS_BENCHMARK") == "1", "设 NETPRESS_BENCHMARK=1 才跑：插 10 万条内容要几十秒");
        var postgres = Environment.GetEnvironmentVariable("NETPRESS_BENCHMARK_POSTGRES") == "1";
        var smoke = Environment.GetEnvironmentVariable("NETPRESS_BENCHMARK_SMOKE") == "1";
        var rows = smoke ? 2000 : Rows;
        await using var container = postgres ? new PostgreSqlBuilder("postgres:17-alpine").Build() : null;
        if (container is not null)
            await container.StartAsync(Ct);
        IDatabaseProvider provider = postgres ? new PostgreSqlDatabaseProvider() : new SqliteDatabaseProvider();
        var databaseName = provider.Name;
        var diagnostics = Environment.GetEnvironmentVariable("NETPRESS_BENCHMARK_EXPLAIN") == "1" ? new QueryDiagnostics() : null;
        if (diagnostics is not null)
            provider = new DiagnosticProvider(provider, diagnostics);
        await using var factory = new SiteFactory(provider, container?.GetConnectionString());
        var failures = new List<string>();
        output.WriteLine($"数据库={databaseName}，数据={rows}，样本=20，模式={(smoke ? "小样（不计正式性能门禁）" : "正式基准")}，EXPLAIN={diagnostics is not null}");
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(JobsPlugin)], cancellationToken: Ct);
        var clock = factory.Fixture.Clock;
        var eventType = site.Shell.Registries.Get<IContentTypeRegistry>().Find("event")!;
        var validator = site.Shell.Services.GetRequiredService<FieldValidator>();

        var categories = new long[3];
        await using (var scope = site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            for (var i = 0; i < categories.Length; i++)
            {
                categories[i] = (await terms.SaveAsync(new TermDraft("category") { Name = $"分类 {i}", Slug = $"c{i}" }, Ct)).Term!.Id;
            }
        }

        var insert = Stopwatch.StartNew();
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            var start = clock.GetUtcNow().UtcDateTime.AddDays(-400);
            for (var batch = 0; batch < rows; batch += 2000)
            {
                var records = new List<(ContentRecord Record, Dictionary<string, JsonElement> Fields)>(2000);
                for (var i = batch; i < batch + 2000; i++)
                {
                    var isPublished = i % 10 != 0;
                    var fields = FieldTypeTests.Fields(("members_only", i % 7 == 0 ? "true" : "false"), ("capacity", (i % 1000).ToString(CultureInfo.InvariantCulture)));
                    records.Add((new ContentRecord
                    {
                        Uid = Guid.CreateVersion7(),
                        Type = "event",
                        Status = isPublished ? ContentStatus.Published : ContentStatus.Draft,
                        Slug = $"event-{i}",
                        Title = $"活动 {i}",
                        Excerpt = i % 97 == 0 ? "含 关键词 的摘要" : null,
                        Body = "{}",
                        Fields = JsonSerializer.Serialize(fields),
                        Locale = "zh-CN",
                        PublishedAt = isPublished ? start.AddMinutes(i * 5) : null,
                    }, fields));
                }

                db.Contents.AddRange(records.Select(static r => r.Record));
                await db.SaveChangesAsync(Ct);
                foreach (var (record, recordFields) in records)
                {
                    foreach (var (field, value) in validator.IndexValues(eventType, recordFields))
                    {
                        db.ContentFieldIndex.Add(new ContentFieldIndexRecord { ContentId = record.Id, Type = "event", Field = field, ValueText = value.Text, ValueNumber = value.Number, ValueTime = value.Time?.UtcDateTime, ValueRef = value.Reference });
                    }

                    db.ContentTerms.Add(new ContentTermRecord { ContentId = record.Id, TermId = categories[(int)(record.Id % 3)] });
                }

                await db.SaveChangesAsync(Ct);
                db.ChangeTracker.Clear();
            }

            await transaction.CommitAsync(Ct);
        }

        output.WriteLine($"插入 {rows} 条内容、{rows * 2} 条索引行、{rows} 条术语关联：{insert.Elapsed.TotalSeconds:F1} s");
        // 新库先生成统计信息，两端都在事务提交后、查询预热前执行，不计入查询样本。
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            if (postgres)
            {
                await db.Database.ExecuteSqlRawAsync("ANALYZE contents", Ct);
                await db.Database.ExecuteSqlRawAsync("ANALYZE content_field_index", Ct);
                await db.Database.ExecuteSqlRawAsync("ANALYZE content_terms", Ct);
            }
            else
            {
                await db.Database.ExecuteSqlRawAsync("ANALYZE", Ct);
            }
        }
        output.WriteLine(postgres ? "ANALYZE=已执行 contents / content_field_index / content_terms（采样前）" : "ANALYZE=已执行 SQLite ANALYZE（采样前）");
        output.WriteLine("索引筛选/字段排序：正式 p95 <100ms；列表翻页、搜索、slug与缓存命中另行报告（保留旧2s上限）。所有测量含查询钩子、总数和结果物化。");

        var published = ContentQuery.For("event").WithStatus(ContentStatus.Published) with { NoCache = true };
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            await Measure("已发布第 1 页", () => contents.QueryAsync(published, Ct));
            await Measure("已发布第 50 页", () => contents.QueryAsync(published.Paged(50), Ct));
            await Measure("按字段过滤 capacity >= 500", () => contents.QueryAsync(published.WhereField("capacity", FieldOp.GreaterOrEqual, 500), Ct), indexed: true);
            await Measure("按字段过滤 members_only = true（与匿名钩子相交为空）", () => contents.QueryAsync(published.WhereField("members_only", FieldOp.Equal, true), Ct), indexed: true);
            await Measure("按字段过滤并按字段排序", () => contents.QueryAsync(published.WhereField("capacity", FieldOp.Less, 100).OrderByFieldValue("capacity", descending: true), Ct), indexed: true);
            await Measure("按术语过滤 category=c1", () => contents.QueryAsync(published.InTerm("category", "c1"), Ct), indexed: true);
            await Measure("表达式钩子 WhereField（匿名）", () => contents.QueryAsync(published, Ct), indexed: true);
            await Measure("搜索「关键词」", () => contents.QueryAsync(published with { Search = "关键词" }, Ct));
            await Measure("按 slug 取单条", () => contents.FindAsync("event", "event-77777", Ct));
            await Measure("缓存命中", () => contents.QueryAsync(published with { NoCache = false }, Ct));
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        async Task Measure<T>(string label, Func<Task<T>> run, bool indexed = false)
        {
            _ = await run();   // 预热（JIT、查询编译）
            var samples = new double[20];
            for (var i = 0; i < samples.Length; i++)
            {
                var watch = Stopwatch.StartNew();
                _ = await run();
                samples[i] = watch.Elapsed.TotalMilliseconds;
            }

            Array.Sort(samples);
            var median = samples[samples.Length / 2];
            var p95 = samples[(int)Math.Ceiling(samples.Length * 0.95) - 1];
            var target = indexed ? 100 : 2000;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{(indexed ? "索引门禁" : "其他测量")}] {label}：中位 {median:F1} ms，p95 {p95:F1} ms，目标<{target}ms{(smoke ? "（仅小样，不判性能）" : "")}"));
            if (!smoke && p95 >= target)
                failures.Add($"{databaseName} {label} p95={p95:F1}ms，目标<{target}ms");
            if (diagnostics is not null)
            {
                diagnostics.Capturing = true;
                try
                { _ = await run(); }
                finally { diagnostics.Capturing = false; }
                await using var scope = site.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                await db.Database.OpenConnectionAsync(Ct);
                await diagnostics.ExplainAsync(db.Database.GetDbConnection(), postgres, label, output, Ct);
            }
        }
    }

    private sealed class DiagnosticProvider(IDatabaseProvider inner, QueryDiagnostics diagnostics) : IDatabaseProvider
    {
        public string Name => inner.Name;
        public IDatabaseFeatures Features => inner.Features;
        public void Configure(DbContextOptionsBuilder options, string connectionString)
        {
            inner.Configure(options, connectionString);
            options.AddInterceptors(diagnostics);
        }
        public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, Assembly migrationsAssembly)
        {
            inner.Configure(options, connectionString, migrationsHistoryTable, migrationsAssembly);
            options.AddInterceptors(diagnostics);
        }
        public NetPress.Plugins.IDistributedLock? CreateLock(string connectionString) => inner.CreateLock(connectionString);
    }

    /// <summary>只在明确开启时挂接；测量之后重放一遍查询，记录实际SQL、参数和同口径只读计划。</summary>
    private sealed class QueryDiagnostics : DbCommandInterceptor
    {
        public bool Capturing { get; set; }
        private readonly List<(string Sql, DbParameter[] Parameters)> _commands = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Capturing)
            {
                _commands.Add((command.CommandText, [.. command.Parameters.Cast<DbParameter>().Select(parameter =>
                {
                    if (parameter is ICloneable clone) return (DbParameter)clone.Clone();
                    var copy = command.CreateParameter();
                    copy.ParameterName = parameter.ParameterName;
                    copy.DbType = parameter.DbType;
                    copy.Value = parameter.Value;
                    return copy;
                })]));
            }
            return ValueTask.FromResult(result);
        }
        public async Task ExplainAsync(DbConnection connection, bool postgres, string label, ITestOutputHelper output, CancellationToken cancellationToken)
        {
            foreach (var (sql, parameters) in _commands)
            {
                output.WriteLine($"EXPLAIN [{label}] SQL:\n{sql}");
                foreach (var parameter in parameters)
                    output.WriteLine($"参数 {parameter.ParameterName} ({parameter.DbType}) = {JsonSerializer.Serialize(parameter.Value)}");
                await using var command = connection.CreateCommand();
                command.CommandText = (postgres ? "EXPLAIN (ANALYZE, BUFFERS, FORMAT TEXT) " : "EXPLAIN QUERY PLAN ") + sql;
                command.Parameters.AddRange(parameters);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    output.WriteLine(string.Join(" | ", Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue)));
            }
            _commands.Clear();
        }
    }
}
