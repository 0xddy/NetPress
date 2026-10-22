using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary>10 万条内容的查询基准（SQLite）。默认跳过：设环境变量 <c>NETPRESS_BENCHMARK=1</c> 才跑，插数据要几十秒。数字记在 32 进度文档里。</summary>
public sealed class BenchmarkTests(ITestOutputHelper output)
{
    private const int Rows = 100_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 十万条内容的查询基准()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("NETPRESS_BENCHMARK") == "1", "设 NETPRESS_BENCHMARK=1 才跑：插 10 万条内容要几十秒");
        await using var factory = new SiteFactory();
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
            for (var batch = 0; batch < Rows; batch += 2000)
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

        output.WriteLine($"插入 {Rows} 条内容、{Rows * 2} 条索引行、{Rows} 条术语关联：{insert.Elapsed.TotalSeconds:F1} s");

        var published = ContentQuery.For("event").WithStatus(ContentStatus.Published) with { NoCache = true };
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            await Measure("已发布第 1 页", () => contents.QueryAsync(published, Ct));
            await Measure("已发布第 50 页", () => contents.QueryAsync(published.Paged(50), Ct));
            await Measure("按字段过滤 capacity >= 500", () => contents.QueryAsync(published.WhereField("capacity", FieldOp.GreaterOrEqual, 500), Ct));
            await Measure("按字段过滤 members_only = true", () => contents.QueryAsync(published.WhereField("members_only", FieldOp.Equal, true), Ct));
            await Measure("按字段过滤并按字段排序", () => contents.QueryAsync(published.WhereField("capacity", FieldOp.Less, 100).OrderByFieldValue("capacity", descending: true), Ct));
            await Measure("按术语过滤 category=c1", () => contents.QueryAsync(published.InTerm("category", "c1"), Ct));
            await Measure("表达式钩子 WhereField（匿名）", () => contents.QueryAsync(published, Ct));
            await Measure("搜索「关键词」", () => contents.QueryAsync(published with { Search = "关键词" }, Ct));
            await Measure("按 slug 取单条", () => contents.FindAsync("event", "event-77777", Ct));
            await Measure("缓存命中", () => contents.QueryAsync(published with { NoCache = false }, Ct));
        }

        async Task Measure<T>(string label, Func<Task<T>> run)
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
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{label}：中位 {median:F1} ms，p95 {p95:F1} ms"));
            Assert.True(p95 < 2000, $"{label} 的 p95 {p95:F0} ms 超过 2 s");
        }
    }
}
