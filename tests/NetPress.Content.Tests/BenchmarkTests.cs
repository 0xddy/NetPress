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
        var concurrency = Environment.GetEnvironmentVariable("NETPRESS_BENCHMARK_CONCURRENCY") == "1";
        var saturationRequested = Environment.GetEnvironmentVariable("NETPRESS_BENCHMARK_SATURATION") == "1";
        var saturation = concurrency && saturationRequested;
        var rows = smoke ? 2000 : Rows;
        var postgresBuilder = postgres ? new PostgreSqlBuilder("postgres:17-alpine") : null;
        if (postgresBuilder is not null && saturation)
        {
            // 64 客户端的并行计划需要动态共享内存。Docker 默认 64 MiB 时会出现 SQLSTATE 53100。
            postgresBuilder = postgresBuilder.WithCreateParameterModifier(static p => (p.HostConfig ??= new()).ShmSize = 512L * 1024 * 1024);
            output.WriteLine("PostgreSQL 高并发测试的容器 /dev/shm 上限为 512 MiB。");
        }
        await using var container = postgresBuilder?.Build();
        if (container is not null)
            await container.StartAsync(Ct);
        IDatabaseProvider provider = postgres ? new PostgreSqlDatabaseProvider() : new SqliteDatabaseProvider();
        var databaseName = provider.Name;
        var diagnostics = Environment.GetEnvironmentVariable("NETPRESS_BENCHMARK_EXPLAIN") == "1" ? new QueryDiagnostics() : null;
        if (diagnostics is not null)
            provider = new DiagnosticProvider(provider, diagnostics);
        await using var factory = new SiteFactory(provider, container?.GetConnectionString());
        var failures = new List<string>();
        output.WriteLine($"数据库={databaseName}，数据={rows}，测量={(saturation ? "高并发读（每档768请求）" : concurrency ? "并发读（每档96请求）" : "串行（20样本）")}，模式={(smoke ? "小样（不计正式性能门禁）" : "正式基准")}，EXPLAIN={diagnostics is not null}");
        if (saturationRequested && !concurrency)
            output.WriteLine("NETPRESS_BENCHMARK_SATURATION=1 需与 NETPRESS_BENCHMARK_CONCURRENCY=1 合用；本次仍运行串行基准。");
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
        var published = ContentQuery.For("event").WithStatus(ContentStatus.Published) with { NoCache = true };
        if (concurrency)
        {
            await MeasureConcurrencyAsync();
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
            return;
        }

        output.WriteLine("索引筛选/字段排序：正式 p95 <100ms；列表翻页、搜索、slug与缓存命中另行报告（保留旧2s上限）。所有测量含查询钩子、总数和结果物化。");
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

        async Task MeasureConcurrencyAsync()
        {
            var requests = saturation ? 768 : 96;
            var clientCounts = saturation ? new[] { 8, 16, 32, 64 } : new[] { 1, 4, 8 };
            var queries = new (string Label, ContentQuery Query)[]
            {
                ("capacity >= 500", published.WhereField("capacity", FieldOp.GreaterOrEqual, 500)),
                ("capacity < 100 降序", published.WhereField("capacity", FieldOp.Less, 100).OrderByFieldValue("capacity", descending: true)),
                ("category=c1", published.InTerm("category", "c1")),
            };
            var expected = new ContentPage[queries.Length];
            await using (var referenceScope = site.CreateScope())
            {
                var contents = referenceScope.ServiceProvider.GetRequiredService<IContentStore>();
                for (var kind = 0; kind < queries.Length; kind++)
                {
                    expected[kind] = await contents.QueryAsync(queries[kind].Query, Ct);
                    Assert.NotEmpty(expected[kind].Items);
                }
            }

            output.WriteLine(saturation
                ? "高并发读（NETPRESS_BENCHMARK_SATURATION=1 与 CONCURRENCY=1）：8/16/32/64独立客户端；每档每客户端预热3次、测量768次（三类各256次）；NoCache，含钩子、count和hydrate；延迟统计含失败请求，不设100ms门禁。EXPLAIN不在并发段重放。"
                : "并发读：1/4/8客户端；每档预热24次、测量96次（三类各32次）；NoCache，含钩子、count和hydrate；延迟统计含失败请求，不设100ms门禁。EXPLAIN不在并发段重放。");
            foreach (var clients in clientCounts)
            {
                var warmupRequests = saturation ? clients * queries.Length : 24;
                var scopes = new List<AsyncServiceScope>(clients);
                try
                {
                    var stores = new IContentStore[clients];
                    for (var client = 0; client < clients; client++)
                    {
                        var scope = site.CreateScope();
                        scopes.Add(scope);
                        stores[client] = scope.ServiceProvider.GetRequiredService<IContentStore>();
                        // 默认各档预热总量相同；高并发模式随客户端数扩展，确保每客户端预热三类查询。
                        for (var request = client; request < warmupRequests; request += clients)
                        {
                            var kind = request % queries.Length;
                            AssertSamePage(expected[kind], await stores[client].QueryAsync(queries[kind].Query, Ct));
                        }
                    }

                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var readyClients = 0;
                    var samples = new double[requests];
                    var pages = new ContentPage?[requests];
                    var errors = new Exception?[requests];
                    // SQLite异步API可能同步完成；显式调度独立工作任务，全部就绪后统一起跑。
                    var workers = Enumerable.Range(0, clients).Select(client => Task.Run(async () =>
                    {
                        if (Interlocked.Increment(ref readyClients) == clients)
                            ready.SetResult();
                        await start.Task.WaitAsync(Ct);
                        // 固定全局序列轮转分配，每档及每客户端都均匀混合三类请求。
                        for (var request = client; request < requests; request += clients)
                        {
                            Ct.ThrowIfCancellationRequested();
                            var watch = Stopwatch.StartNew();
                            try
                            {
                                pages[request] = await stores[client].QueryAsync(queries[request % queries.Length].Query, Ct);
                            }
                            catch (Exception exception)
                            {
                                errors[request] = exception;
                            }
                            finally
                            {
                                samples[request] = watch.Elapsed.TotalMilliseconds;
                            }
                        }
                    }, Ct)).ToArray();
                    await ready.Task.WaitAsync(Ct);
                    var total = Stopwatch.StartNew();
                    start.SetResult();
                    await Task.WhenAll(workers);
                    total.Stop();

                    // 一致性校验在计时之外进行，完整比较总数、页信息和物化内容（含字段与术语）。
                    var failed = 0;
                    for (var request = 0; request < requests; request++)
                    {
                        if (errors[request] is null)
                        {
                            try
                            {
                                AssertSamePage(expected[request % queries.Length], pages[request]!);
                            }
                            catch (Exception exception)
                            {
                                errors[request] = exception;
                            }
                        }
                        if (errors[request] is not { } error)
                            continue;
                        failed++;
                        failures.Add($"{databaseName} 并发{clients} 请求{request} [{queries[request % queries.Length].Label}]：{error}");
                    }

                    output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[并发读] 客户端={clients}，请求={requests}，失败={failed}，成功吞吐={(requests - failed) / total.Elapsed.TotalSeconds:F1} qps，总耗时={total.Elapsed.TotalSeconds:F3} s，整体p50={Percentile(samples, 0.5):F1} ms，p95={Percentile(samples, 0.95):F1} ms"));
                    for (var kind = 0; kind < queries.Length; kind++)
                    {
                        var latencies = samples.Where((_, request) => request % queries.Length == kind).ToArray();
                        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  [{queries[kind].Label}] 请求={latencies.Length}，p95={Percentile(latencies, 0.95):F1} ms"));
                    }
                }
                finally
                {
                    foreach (var scope in scopes)
                        await scope.DisposeAsync();
                }
            }
        }

        static void AssertSamePage(ContentPage expected, ContentPage actual)
        {
            Assert.Equal(expected.Total, actual.Total);
            Assert.Equal(expected.Page, actual.Page);
            Assert.Equal(expected.PageSize, actual.PageSize);
            Assert.Equal(expected.Items, actual.Items);
        }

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

    private static double Percentile(double[] samples, double percentile)
    {
        var ordered = samples.Order().ToArray();
        return ordered[(int)Math.Ceiling(ordered.Length * percentile) - 1];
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
                await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                        output.WriteLine(string.Join(" | ", Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue)));
                }

                // 两个驱动都读完整个结果集，排除内容服务、EF 跟踪和对象组装；仍包含驱动与传输。
                command.CommandText = sql;
                var samples = new double[20];
                var rows = 0;
                for (var sample = -1; sample < samples.Length; sample++)
                {
                    var start = Stopwatch.GetTimestamp();
                    rows = 0;
                    await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                    {
                        object[] values = new object[reader.FieldCount];
                        while (await reader.ReadAsync(cancellationToken))
                        {
                            reader.GetValues(values);
                            rows++;
                        }
                    }
                    if (sample >= 0)
                        samples[sample] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"SQL重放 [{label}] 返回行={rows}，样本={samples.Length}，p50={Percentile(samples, 0.5):F2} ms，p95={Percentile(samples, 0.95):F2} ms"));
            }
            _commands.Clear();
        }
    }
}
