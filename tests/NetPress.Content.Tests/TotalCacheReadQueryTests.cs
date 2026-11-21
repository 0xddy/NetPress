using System.Data.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Plugins.TotalCache;

namespace NetPress.Contents.Tests;

/// <summary>对同一站点的已发布文章观察来源 SQL、查询策略及两次读取之间的事务边界。</summary>
public sealed class TotalCacheReadQueryTests
{
    private const string Route = "/api/netpress.tests.read-query-probe-plugin/v1";

    [Fact]
    public async Task 已发布文章列表按请求共享_事务回滚与旧查询回填不改变公开版本()
    {
        var ct = TestContext.Current.CancellationToken;
        var reads = new SourceReads();
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(TotalCachePlugin), typeof(ReadQueryProbePlugin)],
            kernel => kernel.AddShellServices((shell, _) => shell.ConfigureDbContext<NetPressDbContext>(options => options.AddInterceptors(reads))), cancellationToken: ct);
        var admin = (await TestUsers.CreateAsync(site, ct)).Admin;
        var post = Assert.IsType<Content>((await site.Content.SaveAsync(new ContentDraft("post")
        {
            Slug = "edition",
            Title = "初版",
            Status = ContentStatus.Published,
        }, ct)).Content);
        var settings = await ApiClient.SendAsync(site, "PUT", "/api/netpress.total-cache/v1/read-cache", new
        {
            databaseEnabled = true,
            lifetimeSeconds = 300,
            storage = "memory",
            excludedQueryPaths = new[] { Route + "/internal/*" },
        }, admin, cancellationToken: ct);
        Assert.Equal(StatusCodes.Status200OK, settings.StatusCode);

        await ExpectAsync("/public/list", "初版", fromSource: true);
        await ExpectAsync("/public/list", "初版", fromSource: false);
        await ExpectAsync("/internal/list", "初版", fromSource: true);
        await ExpectAsync("/internal/list", "初版", fromSource: true);
        await ExpectAsync("/public/list", "初版", fromSource: true, header: "X-Test-NoCache");
        await ExpectAsync("/public/list", "初版", fromSource: true, user: admin);
        await ExpectAsync("/public/list", "初版", fromSource: true, user: admin);
        await ExpectAsync("/public/list", "未提交草案", fromSource: true, header: "X-Test-Rollback");
        await ExpectAsync("/public/list", "初版", fromSource: false);
        await ExpectAsync("/public/list", "初版", fromSource: true, header: "X-Test-NoCache");

        // 正文已经从 SQLite 物化，分类查询尚未执行。让另一请求先提交并缓存新版。
        reads.PauseNextTermRead();
        var old = ReadAsync("/public/race");
        try
        {
            await reads.Materialized.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            await using var writer = site.CreateScope();
            var db = writer.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.Equal(1, await db.Contents.Where(row => row.Id == post.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Title, "再版"), ct));
            await ExpectAsync("/public/race", "再版", fromSource: true);
        }
        finally
        {
            reads.Resume.TrySetResult();
        }
        Assert.Equal("初版", await old);
        await ExpectAsync("/public/race", "再版", fromSource: false);
        await ExpectAsync("/public/list", "再版", fromSource: true);
        await ExpectAsync("/public/list", "再版", fromSource: false);

        async Task<string> ReadAsync(string path, string? header = null, ClaimsPrincipal? user = null)
        {
            var response = await ApiClient.GetAsync(site, Route + path, user, header is null ? null : ApiClient.Headers((header, "1")), ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return response.Body;
        }

        async Task ExpectAsync(string path, string title, bool fromSource, string? header = null, ClaimsPrincipal? user = null)
        {
            var before = reads.ContentQueries;
            Assert.Equal(title, await ReadAsync(path, header, user));
            Assert.Equal(fromSource ? 1 : 0, reads.ContentQueries - before);
        }
    }

    private sealed class SourceReads : DbCommandInterceptor
    {
        private int _queries;
        private int _pause;
        public int ContentQueries => Volatile.Read(ref _queries);
        public TaskCompletionSource Materialized { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void PauseNextTermRead() => Volatile.Write(ref _pause, 1);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            var sql = command.CommandText;
            if (sql.Contains("COUNT(*)", StringComparison.Ordinal) && sql.Contains("FROM \"contents\"", StringComparison.Ordinal))
                Interlocked.Increment(ref _queries);
            if (sql.Contains("FROM \"content_terms\"", StringComparison.Ordinal) && Interlocked.Exchange(ref _pause, 0) == 1)
            {
                Materialized.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }
}

/// <summary>测试站内通过内容 SDK 查询公开文章的扩展，允许夹具验证显式回滚时的可见性。</summary>
public sealed class ReadQueryProbePlugin : Plugin
{
    public override void Configure(IShellBuilder shell) => shell.Api.Map("v1", api =>
        api.MapGet("/{section}/{name}", static async (HttpContext http, IContentStore contents, NetPressDbContext db, CancellationToken ct) =>
        {
            var query = ContentQuery.For("post").WithStatus(ContentStatus.Published) with
            {
                Slug = "edition",
                NoCache = http.Request.Headers.ContainsKey("X-Test-NoCache"),
            };
            if (http.Request.Headers.ContainsKey("X-Test-Rollback"))
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await db.Contents.Where(row => row.Slug == "edition").ExecuteUpdateAsync(update => update.SetProperty(row => row.Title, "未提交草案"), ct);
                var pending = await contents.QueryAsync(query, ct);
                await transaction.RollbackAsync(ct);
                return Results.Text(pending.Items.Single().Title);
            }
            return Results.Text((await contents.QueryAsync(query, ct)).Items.Single().Title);
        }));
}
