using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Api;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Identity;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Localization;
using NetPress.Mail;
using NetPress.Media;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Plugins.AntiSpam;
using NetPress.Plugins.AntiSpam.Data;
using NetPress.Plugins.AntiSpam.Engine;
using NetPress.Plugins.Mailer;
using NetPress.Plugins.Mailer.Data;
using NetPress.Routing;
using NetPress.Samples.Events;
using NetPress.Samples.Events.Contracts;
using NetPress.Samples.Events.Data;
using NetPress.Settings;
using NetPress.Shells;
using NetPress.Testing;
using NetPress.Theming;
using NetPress.Users;
using NuGet.Versioning;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NetPress.Integration.Tests;

/// <summary>SQLite、PostgreSQL 和 MySQL 共用的数据库场景。</summary>
internal static class DatabaseAssertions
{
    public static async Task 内容保存查询与前台请求(IDatabaseProvider provider, string connectionString, CancellationToken cancellationToken)
    {
        await using var fixture = new ShellFixture();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Caching:TrackDatabaseWrites"] = "true",
        }).Build();
        var hookProbe = new HookContractAssertions.Probe();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(PostsPlugin), typeof(HookContractAssertions.ContractPlugin), typeof(TermFieldIndexPlugin)],
            configure: static kernel => kernel.ConfigureShell(static options => options.ForwardedServices.Add(typeof(HookContractAssertions.Probe))),
            hostServices: services => services.AddSingleton(hookProbe).AddNetPressData(provider, connectionString, configuration).AddNetPressLocalization().AddNetPressContent().AddNetPressRouting().AddNetPressTheming().AddNetPressBlocks().AddNetPressIdentity().AddNetPressMedia(),
            cancellationToken: cancellationToken);
        var slug = $"roundtrip-{Guid.NewGuid():N}";
        await using (var scope = site.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await provider.MigrateAsync(database, cancellationToken);
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            // 同一批附件同时验证封面分页和超过内容查询单页上限的图库。
            var attachments = Enumerable.Range(0, ContentQuery.MaxPageSize + 1).Select(index => new ContentRecord
            {
                Uid = Guid.NewGuid(),
                Type = "media",
                Status = ContentStatus.Published,
                Locale = "zh-CN",
                Slug = $"{slug}-{index}",
                Title = $"{slug}-{index}",
                Body = """{"v":1,"blocks":[]}""",
                Fields = "{}",
            }).ToArray();
            database.Contents.AddRange(attachments);
            await database.SaveChangesAsync(cancellationToken);
            foreach (var (index, attachment) in attachments.Index())
            {
                database.MediaFiles.Add(new MediaFileRecord
                {
                    ContentId = attachment.Id,
                    FileName = attachment.Slug,
                    MimeType = index switch { 0 => "image/png", 1 => "video/mp4", _ => "audio/mpeg" },
                    Path = attachment.Slug,
                    Storage = "local",
                    Variants = "{}",
                    Sha256 = new string('0', 64),
                });
            }
            await database.SaveChangesAsync(cancellationToken);
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            var ids = attachments.Select(static item => item.Id).ToArray();
            var all = await library.ForIdsAsync([.. ids, ids[0], long.MaxValue], cancellationToken);
            Assert.Equal(ids.Order(), all.Keys.Order());
            var filter = new MediaQuery { MimePrefixes = ["video/", "image/"], Search = slug, PageSize = 1 };
            var first = await library.QueryAsync(filter, cancellationToken);
            var second = await library.QueryAsync(filter with { Page = 2 }, cancellationToken);
            Assert.Equal(2, first.Total);
            Assert.Equal(2, second.Total);
            Assert.Equal(new[] { "image/png", "video/mp4" }, new[] { first.Items.Single().MimeType, second.Items.Single().MimeType }.Order());
            Assert.Equal("image/png", Assert.Single((await library.QueryAsync(new MediaQuery { MimePrefix = "image/", Search = slug }, cancellationToken)).Items).MimeType);
            var saved = await store.SaveAsync(new ContentDraft("post") { Title = "往返", Slug = slug, Status = ContentStatus.Published, Body = BlockTree.FromText("正文 <b>"), Excerpt = "摘要" }, cancellationToken);
            Assert.False(saved.Vetoed);
            var content = saved.Content!;
            Assert.Equal(DateTimeKind.Utc, content.PublishedAt!.Value.UtcDateTime.Kind);

            var loaded = await store.GetAsync(content.Id, cancellationToken);
            Assert.Equal(content, loaded);
            Assert.Equal("正文 &lt;b&gt;", loaded!.Body.Blocks[0].GetString("text"));

            var updated = (await store.SaveAsync(content.ToDraft() with { Title = "往返（改）" }, cancellationToken)).Content!;
            Assert.Equal(1, updated.Version);
            await Assert.ThrowsAsync<ContentConflictException>(() => store.SaveAsync(content.ToDraft() with { Title = "过时" }, cancellationToken));

            var found = await store.QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Published) with { Slug = slug }, cancellationToken);
            Assert.Equal(1, found.Total);
            Assert.Equal("往返（改）", found.Items[0].Title);
            var searched = await store.QueryAsync(new ContentQuery { Search = "往返（改" }, cancellationToken);
            Assert.Contains(searched.Items, c => c.Id == content.Id);
        }

        var response = await site.SendAsync("/" + slug, cancellationToken);
        Assert.Equal(200, response.StatusCode);
        Assert.Matches("<h1\\b[^>]*>往返（改）</h1>", response.Body);
        Assert.Matches("<p\\b[^>]*>正文 &lt;b&gt;</p>", response.Body);
        Assert.Equal(404, (await site.SendAsync("/" + slug + "-missing", cancellationToken)).StatusCode);
        Assert.NotNull(site.Shell.Services.GetRequiredService<IPermalinkRouter>().PermalinkFor("post", slug));

        await 前台搜索正文与相关性分页(site, slug, cancellationToken);

        // 在各数据库上执行主题安装记录与明确卸载回执的查询。
        var packages = site.HostServices.GetRequiredService<IPluginPackageStore>();
        var history = Assert.IsAssignableFrom<IThemePackageSyncHistory>(packages);
        var theme = $"shared-{Guid.NewGuid():N}";
        byte[] bytes = [1, 2, 3];
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using var stream = new MemoryStream(bytes);
        await packages.SaveAsync(new StoredPackageInfo(theme, "1.0.0", hash, "test", null, null, fixture.Clock.GetUtcNow(), bytes.LongLength), stream, cancellationToken);
        var generation = await history.ObserveAsync(theme, hash, cancellationToken);
        Assert.NotNull(generation);
        Assert.False(await history.WasRemovedAsync(theme, generation.Value, cancellationToken));
        Assert.True(await packages.RemoveAsync(theme, cancellationToken: cancellationToken));
        Assert.True(await history.WasRemovedAsync(theme, generation.Value, cancellationToken));

        await 独立连接提交后版本与对象缓存共同更新(site, provider, slug, cancellationToken);
        await 术语字段索引跨库筛选排序与回填(site, provider, connectionString, slug, cancellationToken);
        await HookContractAssertions.VerifyAsync(site, hookProbe, cancellationToken);
    }

    private static async Task 前台搜索正文与相关性分页(TestSite site, string slug, CancellationToken cancellationToken)
    {
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        async Task<Content> Save(ContentDraft draft, string status = ContentStatus.Published) => (await store.SaveAsync(draft with
        {
            Slug = $"{slug}-{draft.Slug}",
            Status = status,
        }, cancellationToken)).Content!;

        var title = await Save(new ContentDraft("post") { Slug = "title", Title = "Violet survey" });
        var reverse = await Save(new ContentDraft("post") { Slug = "reverse", Title = "Survey violet" });
        var excerpt = await Save(new ContentDraft("post") { Slug = "excerpt", Title = "Abstract", Excerpt = "Violet survey" });
        var page = await Save(new ContentDraft("page") { Slug = "body", Title = "Appendix", Body = BlockTree.FromText("Violet survey 路线 100% CAFÉ 路径!_\\完成") });
        _ = await Save(new ContentDraft("page") { Slug = "protected", Title = "Violet survey", Body = BlockTree.FromText("路线"), Password = "protected" });
        _ = await Save(new ContentDraft("page") { Slug = "draft", Title = "Violet survey" }, ContentStatus.Draft);

        var router = scope.ServiceProvider.GetRequiredService<IPermalinkRouter>();
        var query = ContentQuery.FromRoute(new RouteValues { Kind = RouteKind.Search, Path = "/search", Search = "Violet survey", Types = ["post", "page"] }) with { PageSize = 2 };
        var first = await store.QueryAsync(query, cancellationToken);
        var second = await store.QueryAsync(query with { Page = 2 }, cancellationToken);
        Assert.Equal(4, first.Total);
        Assert.Equal(4, second.Total);
        Assert.Equal(new[] { title.Id, reverse.Id }, first.Items.Select(static item => item.Id));
        Assert.Equal(new[] { excerpt.Id, page.Id }, second.Items.Select(static item => item.Id));
        Assert.Equal(reverse.Id, (await store.QueryAsync(query with { Search = "Survey violet" }, cancellationToken)).Items[0].Id);
        Assert.Equal(3, (await store.QueryAsync(query with { Search = "\"Violet survey\"" }, cancellationToken)).Total);
        Assert.Empty((await store.QueryAsync(query with { Search = "Violet -survey" }, cancellationToken)).Items);
        Assert.Equal(reverse.Id, Assert.Single((await store.QueryAsync(query with { Search = "Violet -\"Violet survey\"" }, cancellationToken)).Items).Id);
        Assert.Equal(page.Id, Assert.Single((await store.QueryAsync(query with { Search = "路线 100% café" }, cancellationToken)).Items).Id);
        Assert.Empty((await store.QueryAsync(query with { Search = "100_" }, cancellationToken)).Items);
        Assert.Equal(page.Id, Assert.Single((await store.QueryAsync(query with { Search = "路径!_\\完成" }, cancellationToken)).Items).Id);
        Assert.Empty((await store.QueryAsync(query with { Search = "路径!X\\完成" }, cancellationToken)).Items);
        Assert.Empty((await store.QueryAsync(new ContentQuery { Search = "路线" }, cancellationToken)).Items);

        var publicResult = await site.SendAsync("/search?q=%E8%B7%AF%E7%BA%BF&post_type=page", cancellationToken);
        Assert.Equal(200, publicResult.StatusCode);
        var main = publicResult.Body[publicResult.Body.IndexOf("<main", StringComparison.Ordinal)..];
        Assert.Contains(router.PermalinkFor("page", page.Slug)!, main, StringComparison.Ordinal);
        Assert.DoesNotContain($"{slug}-protected", main, StringComparison.Ordinal);

        // 三库原生倒排索引、中文单字/多字分词、标题联想建议、重建索引且不推进公开输出版本。
        var searchProvider = scope.ServiceProvider.GetRequiredService<NetPress.Search.ISearchProvider>();
        var searchManager = scope.ServiceProvider.GetRequiredService<NetPress.Search.ISearchIndexManager>();
        Assert.Equal("database", searchProvider.Name);

        var singleCjk = await searchProvider.SearchAsync(new NetPress.Search.SearchRequest
        {
            Query = "线",
            Types = ["page"],
            Statuses = [ContentStatus.Published],
            ExcludeProtected = true,
            IncludeSnippets = true,
        }, cancellationToken);
        Assert.Equal(page.Id, Assert.Single(singleCjk.Hits).ContentId);
        Assert.Contains("路线", singleCjk.Hits[0].Snippet ?? "", StringComparison.Ordinal);

        var titleSuggest = await searchProvider.SuggestAsync(new NetPress.Search.SearchSuggestRequest("Viol", ["post"], 5), cancellationToken);
        Assert.Contains(titleSuggest, hit => hit.ContentId == title.Id);

        var pageRevision = site.Shell.Services.GetRequiredService<DatabaseCacheRevision>();
        var beforeRebuildRev = await pageRevision.ReadAsync(cancellationToken);
        var rebuilt = await searchManager.RebuildAsync(cancellationToken: cancellationToken);
        Assert.Equal("database", rebuilt.Provider);
        Assert.True(rebuilt.Indexed >= 5);
        // search_documents 排除在公开输出版本与 MySQL 缓存写追踪之外。
        if (site.Shell.Services.GetRequiredService<IDatabaseProvider>().Name == "mysql")
        {
            Assert.Equal(beforeRebuildRev, await pageRevision.ReadAsync(cancellationToken));
        }

        var afterRebuild = await store.QueryAsync(query, cancellationToken);
        Assert.Equal(4, afterRebuild.Total);
        Assert.Equal(new[] { title.Id, reverse.Id }, afterRebuild.Items.Select(static item => item.Id));
    }

    private static async Task 独立连接提交后版本与对象缓存共同更新(TestSite site, IDatabaseProvider provider, string slug, CancellationToken cancellationToken)
    {
        // 始终复用 Shell 的观察者：SQLite 的 data_version 只能在同一连接上比较。
        var revision = site.Shell.Services.GetRequiredService<DatabaseCacheRevision>();
        var cache = site.Shell.Services.GetRequiredService<IObjectCache>();
        var key = $"revision-test:{slug}";
        var builds = 0;
        async ValueTask<string> ReadDatabase(CancellationToken ct)
        {
            await using var scope = site.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<NetPressDbContext>().Contents
                .AsNoTracking().Where(c => c.Slug == slug).Select(c => c.Title).SingleAsync(ct);
        }
        async ValueTask<string> Build(CancellationToken ct)
        {
            builds++;
            return await ReadDatabase(ct);
        }
        ValueTask<string> ReadCache() => cache.GetOrCreateAsync(key, Build, [], cancellationToken: cancellationToken);

        var stable = await revision.ReadAsync(cancellationToken);
        Assert.True(stable > 0);
        Assert.Equal(stable, await revision.ReadAsync(cancellationToken));
        Assert.Equal(stable, await revision.ReadAsync(cancellationToken));
        var original = await ReadDatabase(cancellationToken);
        Assert.Equal(original, await ReadCache());
        Assert.Equal(original, await ReadCache());
        Assert.Equal(1, builds);

        await using var writerScope = site.CreateScope();
        var writer = writerScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        // 原生 SQL 绕过 SaveChanges；独立读取连接只能看见已提交内容。
        await using (var transaction = await writer.Database.BeginTransactionAsync(cancellationToken))
        {
            Assert.Equal(1, await writer.Database.ExecuteSqlInterpolatedAsync($"UPDATE contents SET title = {"应回滚"} WHERE slug = {slug}", cancellationToken));
            var duringWrite = await revision.ReadAsync(cancellationToken);
            Assert.True(duringWrite >= stable);
            if (provider.Name is "sqlite" or "mysql")
                Assert.Equal(stable, duringWrite);
            Assert.Equal(original, await ReadDatabase(cancellationToken));
            Assert.Equal(original, await ReadCache());
            await transaction.RollbackAsync(cancellationToken);
            var afterRollback = await revision.ReadAsync(cancellationToken);
            Assert.True(afterRollback >= duringWrite);
            if (provider.Name == "mysql")
                Assert.Equal(stable, afterRollback);
            Assert.Equal(afterRollback, await revision.ReadAsync(cancellationToken));
            Assert.Equal(original, await ReadCache());
        }

        // PostgreSQL 的快照可在事务开始或回滚时变化，提交必须仍产生新代。
        await using (var transaction = await writer.Database.BeginTransactionAsync(cancellationToken))
        {
            Assert.Equal(1, await writer.Contents.Where(c => c.Slug == slug)
                .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.Title, "跨连接已提交"), cancellationToken));
            var beforeCommit = await revision.ReadAsync(cancellationToken);
            Assert.Equal(original, await ReadCache());
            await transaction.CommitAsync(cancellationToken);
            var afterCommit = await revision.ReadAsync(cancellationToken);
            Assert.True(afterCommit > beforeCommit);
            Assert.Equal(afterCommit, await revision.ReadAsync(cancellationToken));
            var previousBuilds = builds;
            Assert.Equal("跨连接已提交", await ReadCache());
            Assert.Equal(previousBuilds + 1, builds);
            Assert.Equal("跨连接已提交", await ReadCache());
            Assert.Equal(previousBuilds + 1, builds);
        }

        // 建值读取后、回填缓存前提交，旧结果可以返回本次调用，但不能复用到下次。
        cache.Remove(key);
        var beforeRace = builds;
        var raced = await cache.GetOrCreateAsync(key, async ct =>
        {
            var old = await Build(ct);
            Assert.Equal(1, await writer.Database.ExecuteSqlInterpolatedAsync($"UPDATE contents SET title = {"建值期间已提交"} WHERE slug = {slug}", ct));
            return old;
        }, [], cancellationToken: cancellationToken);
        Assert.Equal("跨连接已提交", raced);
        Assert.Equal("建值期间已提交", await ReadCache());
        Assert.Equal(beforeRace + 2, builds);
        Assert.Equal("建值期间已提交", await ReadCache());
        Assert.Equal(beforeRace + 2, builds);
    }

    public static async Task 插件自建表的迁移与读写(IDatabaseProvider provider, string connectionString, CancellationToken cancellationToken)
    {
        // Events 示例共用一套中立迁移，由 Shell 构建步骤执行。
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(EventsPlugin), typeof(PostsPlugin), typeof(CommentsPlugin), typeof(AntiSpamPlugin), typeof(MailerPlugin)],
            hostServices: services => services.AddNetPressData(provider, connectionString).AddNetPressLocalization().AddNetPressContent().AddNetPressRouting().AddNetPressTheming().AddNetPressBlocks().AddNetPressIdentity().AddNetPressJobs().AddNetPressMail().AddNetPressMedia().AddNetPressApi(),
            cancellationToken: cancellationToken);

        await using var scope = site.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EventsDbContext>();
        Assert.Equal("netpress_samples_events_", db.TablePrefix);
        Assert.Contains(await db.Database.GetAppliedMigrationsAsync(cancellationToken), static m => m.EndsWith("_Initial", StringComparison.Ordinal));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(cancellationToken));
        var publication = Assert.IsAssignableFrom<IPublicPageRevisionProvider>(provider);
        using var publicRevision = publication.CreatePageRevision(connectionString);
        using var secondReader = publication.CreatePageRevision(connectionString);
        var core = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        await 公开输出版本只在业务事务提交后前进(provider, core, db, publicRevision, secondReader, cancellationToken);

        using var revision = provider.Name == "mysql" && provider is IDatabaseCacheRevisionProvider tracked
            ? tracked.CreateCacheRevision(connectionString)
            : null;
        var beforeRegistration = revision is null ? 0 : await revision.ReadAsync(cancellationToken);
        var beforePublicRegistration = await publicRevision.ReadAsync(cancellationToken);

        // 自增主键、唯一索引与幂等的重复报名在各数据库上行为一致。
        var slug = $"party-{Guid.NewGuid():N}";
        var calendar = scope.ServiceProvider.GetRequiredService<IEventCalendar>();
        Assert.Equal(1, await calendar.RegisterAsync(slug, "张三", "A@example.com", cancellationToken));
        Assert.Equal(1, await calendar.RegisterAsync(slug, "张三（改）", "a@example.com", cancellationToken));
        Assert.Equal(2, await calendar.RegisterAsync(slug, "李四", "b@example.com", cancellationToken));

        var rows = await db.Registrations.Where(r => r.EventSlug == slug).OrderBy(static r => r.Id).ToListAsync(cancellationToken);
        Assert.Equal(["a@example.com", "b@example.com"], rows.Select(static r => r.Email));
        Assert.All(rows, static r => Assert.True(r.Id > 0, "自增主键没生效"));
        Assert.Equal("张三（改）", rows[0].Name);
        if (revision is not null)
            Assert.True(await revision.ReadAsync(cancellationToken) > beforeRegistration);
        var afterRegistration = await publicRevision.ReadAsync(cancellationToken);
        Assert.True(afterRegistration > beforePublicRegistration);
        Assert.Equal(afterRegistration, await secondReader.ReadAsync(cancellationToken));

        // 原始 SQL 同样被插件表的事务触发器观察。
        const string newName = "原始 SQL 更新";
        var registrationId = rows[0].Id;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE netpress_samples_events_registrations SET name = {newName} WHERE id = {registrationId}", cancellationToken));
            Assert.Equal(afterRegistration, await secondReader.ReadAsync(cancellationToken));
            await transaction.RollbackAsync(cancellationToken);
        }
        Assert.Equal(afterRegistration, await publicRevision.ReadAsync(cancellationToken));
        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM netpress_samples_events_registrations WHERE id = {registrationId}", cancellationToken));
        var afterDelete = await publicRevision.ReadAsync(cancellationToken);
        Assert.True(afterDelete > afterRegistration);
        Assert.Equal(afterDelete, await secondReader.ReadAsync(cancellationToken));

        if (provider.Name == "postgresql")
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlRawAsync("TRUNCATE TABLE netpress_samples_events_registrations", cancellationToken);
            Assert.Equal(afterDelete, await secondReader.ReadAsync(cancellationToken));
            await transaction.CommitAsync(cancellationToken);
            Assert.True(await publicRevision.ReadAsync(cancellationToken) > afterDelete);
        }

        // 插件可以使用 int 主键；添加自增不能把列改宽，否则同类型的外键将无法创建。
        var migration = new MigrationBuilder(db.Database.ProviderName);
        migration.CreateTable("np_identity_int", columns => new
        {
            id = columns.Column<int>(nullable: false),
            title = columns.Column<string>(maxLength: 20, nullable: false),
        }, constraints: table => table.PrimaryKey("pk_np_identity_int", static row => row.id));
        migration.AddIdentity("np_identity_int");
        migration.CreateTable("np_identity_ref", columns => new
        {
            id = columns.Column<int>(nullable: false),
            parent_id = columns.Column<int>(nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("pk_np_identity_ref", static row => row.id);
            table.ForeignKey("fk_np_identity_ref", static row => row.parent_id, "np_identity_int", "id");
        });
        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(migration.Operations))
            await db.Database.ExecuteSqlRawAsync(command.CommandText, cancellationToken);
        await db.Database.ExecuteSqlRawAsync("INSERT INTO np_identity_int (title) VALUES ('first'), ('second')", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("INSERT INTO np_identity_ref (id, parent_id) VALUES (1, 2)", cancellationToken);
        var integerIds = await db.Database.SqlQueryRaw<int>("SELECT id AS Value FROM np_identity_int ORDER BY id").ToArrayAsync(cancellationToken);
        Assert.Equal([1, 2], integerIds);

        await 插件模型公开修订声明与双向升级(provider, connectionString, db, publicRevision, secondReader, cancellationToken);
        await 反垃圾三库迁移并发信誉与叶节点安全删除(site, publicRevision, cancellationToken);
        await 邮件插件三库迁移日志与零缓存失效(site, publicRevision, cancellationToken);
        await 动态可回收插件迁移与跨库唯一键及只读拒迁(provider, connectionString, cancellationToken);
        await 用户关系筛选排序与角色统计(site, provider, connectionString, publicRevision, cancellationToken);
        await OAuth清理任务与删用户原子一致性(site, cancellationToken);
    }

    private static async Task OAuth清理任务与删用户原子一致性(TestSite site, CancellationToken cancellationToken)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        long activeUserId;
        long deletedUserId;
        string appId;
        string activeAuthId;
        string recentRedeemedTokenId;
        string recentValidTokenId;
        string oldExpiredTokenId;
        string oldRevokedAuthId;
        string oldRevokedTokenId;
        string orphanAuthId;
        string orphanTokenId;
        long pruneJobId;

        await using (var setup = site.CreateScope())
        {
            var users = setup.ServiceProvider.GetRequiredService<IUserDirectory>();
            var activeSaved = await users.SaveAsync(new UserDraft
            {
                UserName = $"oauth_keep_{tag}",
                Email = $"oauth_keep_{tag}@example.test",
                Roles = [CoreRoles.Author],
            }, "SecretPass123!", cancellationToken);
            Assert.False(activeSaved.Vetoed, string.Join("；", activeSaved.Messages));
            activeUserId = activeSaved.User!.Id;

            var deletedSaved = await users.SaveAsync(new UserDraft
            {
                UserName = $"oauth_del_{tag}",
                Email = $"oauth_del_{tag}@example.test",
                Roles = [CoreRoles.Author],
            }, "SecretPass123!", cancellationToken);
            Assert.False(deletedSaved.Vetoed, string.Join("；", deletedSaved.Messages));
            deletedUserId = deletedSaved.User!.Id;

            var apps = setup.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var authorizations = setup.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
            var tokens = setup.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
            var clock = setup.ServiceProvider.GetRequiredService<TimeProvider>();

            var createdApp = await apps.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = $"prune-app-{tag}",
                ClientType = ClientTypes.Public,
                ApplicationType = ApplicationTypes.Web,
                ConsentType = ConsentTypes.Explicit,
                DisplayName = "OAuth 三库清理测试应用",
                RedirectUris = { new Uri("https://prune.example/callback") },
                Permissions =
                {
                    Permissions.Endpoints.Authorization,
                    Permissions.Endpoints.Token,
                    Permissions.Endpoints.Revocation,
                    Permissions.GrantTypes.AuthorizationCode,
                    Permissions.GrantTypes.RefreshToken,
                    Permissions.ResponseTypes.Code,
                },
            }, cancellationToken);
            appId = (await apps.GetIdAsync(createdApp, cancellationToken))!;

            // 构造时间戳：官方 PruneAsync 对过期时间比较系统 UTC 时间，对创建阈值比较 TimeProvider - 30d。
            var fakeNow = clock.GetUtcNow();
            var realUtcNow = TimeProvider.System.GetUtcNow();
            var oldCreated = fakeNow.AddDays(-45);
            if (oldCreated > realUtcNow.AddDays(-45))
            {
                oldCreated = realUtcNow.AddDays(-45);
            }

            var pastExpiration = oldCreated.AddHours(1);
            var activeSubject = activeUserId.ToString(CultureInfo.InvariantCulture);

            // 1. 活跃用户的有效 Permanent 授权 + 重放窗口内的已兑换令牌与有效令牌（均不得被清理）
            var activeAuth = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = appId,
                CreationDate = fakeNow.AddDays(-5),
                Status = Statuses.Valid,
                Subject = activeSubject,
                Type = AuthorizationTypes.Permanent,
                Scopes = { Scopes.OfflineAccess },
            }, cancellationToken);
            activeAuthId = (await authorizations.GetIdAsync(activeAuth, cancellationToken))!;

            var recentRedeemed = await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = appId,
                AuthorizationId = activeAuthId,
                CreationDate = fakeNow.AddDays(-2),
                ExpirationDate = realUtcNow.AddDays(25),
                RedemptionDate = fakeNow.AddDays(-1),
                ReferenceId = $"recent-redeemed-{tag}",
                Status = Statuses.Redeemed,
                Subject = activeSubject,
                Type = TokenTypeHints.RefreshToken,
            }, cancellationToken);
            recentRedeemedTokenId = (await tokens.GetIdAsync(recentRedeemed, cancellationToken))!;

            var recentValid = await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = appId,
                AuthorizationId = activeAuthId,
                CreationDate = fakeNow.AddDays(-1),
                ExpirationDate = realUtcNow.AddDays(29),
                ReferenceId = $"recent-valid-{tag}",
                Status = Statuses.Valid,
                Subject = activeSubject,
                Type = TokenTypeHints.RefreshToken,
            }, cancellationToken);
            recentValidTokenId = (await tokens.GetIdAsync(recentValid, cancellationToken))!;

            // 2. 超出保留期的已过期令牌与废弃授权（应由官方 PruneAsync 清理）
            var oldExpired = await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = appId,
                AuthorizationId = activeAuthId,
                CreationDate = oldCreated,
                ExpirationDate = pastExpiration,
                ReferenceId = $"old-expired-{tag}",
                Status = Statuses.Valid,
                Subject = activeSubject,
                Type = TokenTypeHints.AccessToken,
            }, cancellationToken);
            oldExpiredTokenId = (await tokens.GetIdAsync(oldExpired, cancellationToken))!;

            var oldRevokedAuth = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = appId,
                CreationDate = oldCreated,
                Status = Statuses.Revoked,
                Subject = activeSubject,
                Type = AuthorizationTypes.Permanent,
            }, cancellationToken);
            oldRevokedAuthId = (await authorizations.GetIdAsync(oldRevokedAuth, cancellationToken))!;

            var oldRevokedToken = await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = appId,
                AuthorizationId = oldRevokedAuthId,
                CreationDate = oldCreated,
                ExpirationDate = pastExpiration,
                ReferenceId = $"old-revoked-{tag}",
                Status = Statuses.Revoked,
                Subject = activeSubject,
                Type = TokenTypeHints.RefreshToken,
            }, cancellationToken);
            oldRevokedTokenId = (await tokens.GetIdAsync(oldRevokedToken, cancellationToken))!;

            // 3. 历史删用户残留孤儿授权与令牌（前后两批孤儿用于验证持久化轮转游标跨周期全表覆盖）
            const string orphanSubjectBefore = "999999990";
            var orphanAuthBefore = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = appId,
                CreationDate = fakeNow.AddDays(-1),
                Status = Statuses.Valid,
                Subject = orphanSubjectBefore,
                Type = AuthorizationTypes.Permanent,
            }, cancellationToken);
            var orphanAuthBeforeId = (await authorizations.GetIdAsync(orphanAuthBefore, cancellationToken))!;
            var orphanTokenBefore = await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = appId,
                AuthorizationId = orphanAuthBeforeId,
                CreationDate = fakeNow.AddDays(-1),
                ExpirationDate = realUtcNow.AddDays(29),
                ReferenceId = $"orphan-token-before-{tag}",
                Status = Statuses.Valid,
                Subject = orphanSubjectBefore,
                Type = TokenTypeHints.RefreshToken,
            }, cancellationToken);
            var orphanTokenBeforeId = (await tokens.GetIdAsync(orphanTokenBefore, cancellationToken))!;

            // 将游标预置到 orphanAuthBeforeId 处（模拟大表上一轮停在中间位置），再在游标之后插入一条新孤儿记录
            var settingStore = setup.ServiceProvider.GetRequiredService<NetPress.Settings.ISettingStore>();
            var midCursor = JsonDocument.Parse(
                $"{{\"authorization_id\":{orphanAuthBeforeId},\"token_id\":{orphanTokenBeforeId}}}").RootElement.Clone();
            await settingStore.SaveAsync("identity.oauth.prune_cursor", midCursor, owner: "netpress.identity", cancellationToken);

            const string orphanSubject = "999999991";
            var orphanAuth = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = appId,
                CreationDate = fakeNow.AddDays(-1),
                Status = Statuses.Valid,
                Subject = orphanSubject,
                Type = AuthorizationTypes.Permanent,
            }, cancellationToken);
            orphanAuthId = (await authorizations.GetIdAsync(orphanAuth, cancellationToken))!;

            var orphanToken = await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = appId,
                AuthorizationId = orphanAuthId,
                CreationDate = fakeNow.AddDays(-1),
                ExpirationDate = realUtcNow.AddDays(29),
                ReferenceId = $"orphan-token-{tag}",
                Status = Statuses.Valid,
                Subject = orphanSubject,
                Type = TokenTypeHints.RefreshToken,
            }, cancellationToken);
            orphanTokenId = (await tokens.GetIdAsync(orphanToken, cancellationToken))!;

            // 4. 待删除用户的活跃授权与令牌（用于验证 UserDirectory.DeleteAsync 事务内原子清理与失败回滚）
            var deletedSubject = deletedUserId.ToString(CultureInfo.InvariantCulture);
            var delAuth = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = appId,
                CreationDate = fakeNow,
                Status = Statuses.Valid,
                Subject = deletedSubject,
                Type = AuthorizationTypes.Permanent,
                Scopes = { Scopes.OfflineAccess },
            }, cancellationToken);
            var delAuthId = (await authorizations.GetIdAsync(delAuth, cancellationToken))!;

            await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = appId,
                AuthorizationId = delAuthId,
                CreationDate = fakeNow,
                ExpirationDate = realUtcNow.AddDays(29),
                ReferenceId = $"del-user-token-{tag}",
                Status = Statuses.Valid,
                Subject = deletedSubject,
                Type = TokenTypeHints.RefreshToken,
            }, cancellationToken);

            // 5. 供并发级联撤销验证的第二条活跃授权与多枚令牌
            var raceAuth = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = appId,
                CreationDate = fakeNow,
                Status = Statuses.Valid,
                Subject = activeSubject,
                Type = AuthorizationTypes.Permanent,
                Scopes = { Scopes.OfflineAccess },
            }, cancellationToken);
            var raceAuthId = (await authorizations.GetIdAsync(raceAuth, cancellationToken))!;
            var raceTokenIds = new List<string>(3);
            for (var i = 0; i < 3; i++)
            {
                var rt = await tokens.CreateAsync(new OpenIddictTokenDescriptor
                {
                    ApplicationId = appId,
                    AuthorizationId = raceAuthId,
                    CreationDate = fakeNow,
                    ExpirationDate = realUtcNow.AddDays(29),
                    ReferenceId = $"race-revoke-token-{i}-{tag}",
                    Status = Statuses.Valid,
                    Subject = activeSubject,
                    Type = i == 0 ? TokenTypeHints.RefreshToken : TokenTypeHints.AccessToken,
                }, cancellationToken);
                raceTokenIds.Add((await tokens.GetIdAsync(rt, cancellationToken))!);
            }

            // 第一轮入队并执行 oauth.prune：从游标继续扫完后半段并清除 orphanAuth，随后游标归零
            var queue = setup.ServiceProvider.GetRequiredService<IJobQueue>();
            var enqueued = await queue.EnqueueAsync("oauth.prune", cancellationToken: cancellationToken);
            pruneJobId = enqueued.Id;

            // 将辅助 ID 暂存以便外层校验
            setup.ServiceProvider.GetRequiredService<NetPressDbContext>();
            _ = (orphanAuthBeforeId, orphanTokenBeforeId, raceAuthId, raceTokenIds);
        }

        var runner = site.Shell.Services.GetRequiredService<IJobRunner>();
        Assert.True(await runner.RunPendingAsync(10, cancellationToken) >= 1);

        // 第一轮完成后验证：后半段孤儿已清除，游标已归零，前半段孤儿尚在；再执行第二轮从表头清除前半段孤儿
        long secondPruneJobId;
        await using (var midVerify = site.CreateScope())
        {
            var queue = midVerify.ServiceProvider.GetRequiredService<IJobQueue>();
            var finishedJob = await queue.GetAsync(pruneJobId, cancellationToken);
            Assert.NotNull(finishedJob);
            Assert.True(finishedJob.Status == JobStatus.Succeeded, $"oauth.prune 第一轮执行失败（status={finishedJob.Status}）：{finishedJob.LastError}");
            var authorizations = midVerify.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
            var tokens = midVerify.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
            var settingStore = midVerify.ServiceProvider.GetRequiredService<NetPress.Settings.ISettingStore>();

            Assert.Null(await tokens.FindByIdAsync(orphanTokenId, cancellationToken));
            Assert.Null(await authorizations.FindByIdAsync(orphanAuthId, cancellationToken));
            var cursorAfterRun1 = await settingStore.GetAsync("identity.oauth.prune_cursor", cancellationToken);
            Assert.NotNull(cursorAfterRun1);
            Assert.Equal(0, cursorAfterRun1.Value.GetProperty("authorization_id").GetInt64());
            Assert.Equal(0, cursorAfterRun1.Value.GetProperty("token_id").GetInt64());

            var db = midVerify.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.True(await db.Set<OpenIddictEntityFrameworkCoreAuthorization<long>>().AnyAsync(a => a.Subject == "999999990", cancellationToken));

            secondPruneJobId = (await queue.EnqueueAsync("oauth.prune", cancellationToken: cancellationToken)).Id;
        }

        Assert.True(await runner.RunPendingAsync(10, cancellationToken) >= 1);

        string raceGrantId;
        await using (var verify = site.CreateScope())
        {
            var queue = verify.ServiceProvider.GetRequiredService<IJobQueue>();
            var finishedJob2 = await queue.GetAsync(secondPruneJobId, cancellationToken);
            Assert.NotNull(finishedJob2);
            Assert.True(finishedJob2.Status == JobStatus.Succeeded, $"oauth.prune 第二轮执行失败（status={finishedJob2.Status}）：{finishedJob2.LastError}");
            var authorizations = verify.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
            var tokens = verify.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
            var users = verify.ServiceProvider.GetRequiredService<IUserDirectory>();
            var db = verify.ServiceProvider.GetRequiredService<NetPressDbContext>();

            // 两轮轮转后：过期令牌、废弃旧授权与前后两批历史孤儿全部清除；活跃永久授权及 30 天重放窗口内令牌全部保留
            Assert.NotNull(await authorizations.FindByIdAsync(activeAuthId, cancellationToken));
            Assert.NotNull(await tokens.FindByIdAsync(recentRedeemedTokenId, cancellationToken));
            Assert.NotNull(await tokens.FindByIdAsync(recentValidTokenId, cancellationToken));
            Assert.Null(await tokens.FindByIdAsync(oldExpiredTokenId, cancellationToken));
            Assert.Null(await tokens.FindByIdAsync(oldRevokedTokenId, cancellationToken));
            Assert.Null(await authorizations.FindByIdAsync(oldRevokedAuthId, cancellationToken));
            Assert.Equal(0, await db.Set<OpenIddictEntityFrameworkCoreAuthorization<long>>().CountAsync(a => a.Subject == "999999990", cancellationToken));
            Assert.Equal(0, await db.Set<OpenIddictEntityFrameworkCoreToken<long>>().CountAsync(t => t.Subject == "999999990", cancellationToken));

            // 删用户事务回滚验证：目标转交用户不存在或外层事务回滚时，用户、授权与令牌均完整保留
            var deletedSubject = deletedUserId.ToString(CultureInfo.InvariantCulture);
            await Assert.ThrowsAsync<UserNotFoundException>(() => users.DeleteAsync(deletedUserId, reassignTo: 999_999_999, cancellationToken));
            Assert.NotNull(await users.GetAsync(deletedUserId, cancellationToken));
            Assert.True(await db.Set<OpenIddictEntityFrameworkCoreToken<long>>().AnyAsync(t => t.Subject == deletedSubject, cancellationToken));
            Assert.True(await db.Set<OpenIddictEntityFrameworkCoreAuthorization<long>>().AnyAsync(a => a.Subject == deletedSubject, cancellationToken));

            await using (var rollbackTx = await db.Database.BeginTransactionAsync(cancellationToken))
            {
                Assert.True(await users.DeleteAsync(deletedUserId, activeUserId, cancellationToken));
                await rollbackTx.RollbackAsync(cancellationToken);
            }
        }

        // 外层事务回滚后独立作用域核对：用户与 OAuth 记录全部回滚恢复
        await using (var afterRollback = site.CreateScope())
        {
            var users = afterRollback.ServiceProvider.GetRequiredService<IUserDirectory>();
            var db = afterRollback.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var deletedSubject = deletedUserId.ToString(CultureInfo.InvariantCulture);
            Assert.NotNull(await users.GetAsync(deletedUserId, cancellationToken));
            Assert.True(await db.Set<OpenIddictEntityFrameworkCoreToken<long>>().AnyAsync(t => t.Subject == deletedSubject, cancellationToken));
            Assert.True(await db.Set<OpenIddictEntityFrameworkCoreAuthorization<long>>().AnyAsync(a => a.Subject == deletedSubject, cancellationToken));

            // 正式删除用户：事务内原子清理其全部 oauth_tokens 与 oauth_authorizations，不影响其他用户
            Assert.True(await users.DeleteAsync(deletedUserId, activeUserId, cancellationToken));
            Assert.Equal(0, await db.Set<OpenIddictEntityFrameworkCoreToken<long>>().CountAsync(t => t.Subject == deletedSubject, cancellationToken));
            Assert.Equal(0, await db.Set<OpenIddictEntityFrameworkCoreAuthorization<long>>().CountAsync(a => a.Subject == deletedSubject, cancellationToken));

            var activeAuthKey = long.Parse(activeAuthId, CultureInfo.InvariantCulture);
            var activeSubject = activeUserId.ToString(CultureInfo.InvariantCulture);
            raceGrantId = (await db.Set<OpenIddictEntityFrameworkCoreAuthorization<long>>().AsNoTracking()
                .Where(a => a.Subject == activeSubject && a.Id != activeAuthKey && a.Status == Statuses.Valid)
                .Select(static a => a.Id)
                .SingleAsync(cancellationToken)).ToString(CultureInfo.InvariantCulture);
        }

        // 通过真实 SDK IOAuthApplicationService.RevokeGrantAsync 执行事务级联撤销（覆盖三库含 MySQL DisableBulkOperations + 幂等重复撤销 + 并发重试）
        async Task<bool> InvokeSdkRevokeGrantAsync(string grantId)
        {
            await using var revokeScope = site.CreateScope();
            var httpAccessor = revokeScope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
            httpAccessor.HttpContext = new DefaultHttpContext
            {
                User = NetPressClaims.ForUser(activeUserId, $"oauth_keep_{tag}"),
                RequestServices = revokeScope.ServiceProvider,
            };
            var service = revokeScope.ServiceProvider.GetRequiredService<IOAuthApplicationService>();
            return await service.RevokeGrantAsync(grantId, cancellationToken);
        }

        Assert.True(await InvokeSdkRevokeGrantAsync(activeAuthId));
        Assert.False(await InvokeSdkRevokeGrantAsync(activeAuthId));

        // 并发双撤销竞争（含 MySQL DisableBulkOperations 逐条保存）：不得抛出未处理 500 / AggregateException，最终全部撤销
        var concurrentRevokeOutcomes = await Task.WhenAll(
            InvokeSdkRevokeGrantAsync(raceGrantId),
            InvokeSdkRevokeGrantAsync(raceGrantId));
        Assert.True(concurrentRevokeOutcomes.Count(static x => x) is 1 or 2);

        // 在独立作用域内重查最终持久化状态
        await using (var verifyRevoked = site.CreateScope())
        {
            var tokens = verifyRevoked.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
            var authorizations = verifyRevoked.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
            var db = verifyRevoked.ServiceProvider.GetRequiredService<NetPressDbContext>();

            var revokedAuth = await authorizations.FindByIdAsync(activeAuthId, cancellationToken);
            Assert.NotNull(revokedAuth);
            Assert.True(await authorizations.HasStatusAsync(revokedAuth!, Statuses.Revoked, cancellationToken));
            var revokedToken = await tokens.FindByIdAsync(recentValidTokenId, cancellationToken);
            Assert.NotNull(revokedToken);
            Assert.True(await tokens.HasStatusAsync(revokedToken!, Statuses.Revoked, cancellationToken));

            var raceGrantKey = long.Parse(raceGrantId, CultureInfo.InvariantCulture);
            var raceAuthAfter = await authorizations.FindByIdAsync(raceGrantId, cancellationToken);
            Assert.NotNull(raceAuthAfter);
            Assert.True(await authorizations.HasStatusAsync(raceAuthAfter!, Statuses.Revoked, cancellationToken));
            Assert.Equal(0, await db.Set<OpenIddictEntityFrameworkCoreToken<long>>()
                .CountAsync(t => EF.Property<long?>(t, "AuthorizationId") == raceGrantKey && t.Status == Statuses.Valid, cancellationToken));
        }
    }

    private static async Task 用户关系筛选排序与角色统计(
        TestSite site,
        IDatabaseProvider provider,
        string connectionString,
        DatabaseCacheRevision publicRevision,
        CancellationToken cancellationToken)
    {
        await using var scope = site.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
        var roles = scope.ServiceProvider.GetRequiredService<IRoleDirectory>();

        // 1. 通过三库中性 MigrationBuilder 创建临时关系表（非事务 DDL，兼容 MySQL）
        var migration = new MigrationBuilder(db.Database.ProviderName);
        migration.CreateTable("np_test_user_memberships", columns => new
        {
            id = columns.Column<int>(nullable: false),
            user_id = columns.Column<long>(nullable: false),
            tier = columns.Column<string>(maxLength: 32, nullable: false),
            is_active = columns.Column<int>(nullable: false),
        }, constraints: table => table.PrimaryKey("pk_np_test_user_memberships", static row => row.id));
        migration.CreateTable("np_test_user_wallets", columns => new
        {
            user_id = columns.Column<long>(nullable: false),
            balance_cents = columns.Column<long>(nullable: true),
        }, constraints: table => table.PrimaryKey("pk_np_test_user_wallets", static row => row.user_id));
        migration.CreateTable("np_test_user_dup_sort", columns => new
        {
            id = columns.Column<int>(nullable: false),
            user_id = columns.Column<long>(nullable: false),
            sort_value = columns.Column<long>(nullable: false),
        }, constraints: table => table.PrimaryKey("pk_np_test_user_dup_sort", static row => row.id));

        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(migration.Operations))
        {
            await db.Database.ExecuteSqlRawAsync(command.CommandText, cancellationToken);
        }

        try
        {
            var runTag = "ureg-" + Guid.NewGuid().ToString("N")[..8];
            async Task<User> CreateUser(string suffix, params string[] userRoles)
            {
                var name = $"{runTag}_{suffix}";
                var res = await users.SaveAsync(new UserDraft { UserName = name, Email = $"{name}@example.test", DisplayName = name, Roles = userRoles }, "SecretPass123!", cancellationToken);
                Assert.False(res.Vetoed, string.Join("；", res.Messages));
                return res.User!;
            }

            var uNeg = await CreateUser("neg", CoreRoles.Subscriber);
            var uZero = await CreateUser("zero", CoreRoles.Editor);
            var uTie1 = await CreateUser("tie1", CoreRoles.Author, CoreRoles.Editor);
            var uTie2 = await CreateUser("tie2", CoreRoles.Author);
            var uTop = await CreateUser("top", CoreRoles.Administrator);
            var uNull = await CreateUser("null");
            var uMissing = await CreateUser("missing");

            // 刻意给 uTie1 插两行有效会员记录以验证 EXISTS 去重语义；给 np_test_user_dup_sort 插重复 user_id 验证排序唯一性防护
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO np_test_user_memberships (id, user_id, tier, is_active) VALUES
                    (1, {uTie1.Id}, {runTag + "-vip"}, 1),
                    (2, {uTie1.Id}, {runTag + "-vip"}, 1),
                    (3, {uTop.Id}, {runTag + "-vip"}, 1),
                    (4, {uNeg.Id}, {runTag + "-basic"}, 0),
                    (5, {uZero.Id}, {runTag + "-basic"}, 1);
                INSERT INTO np_test_user_wallets (user_id, balance_cents) VALUES
                    ({uNeg.Id}, -500),
                    ({uZero.Id}, 0),
                    ({uTie1.Id}, 1000),
                    ({uTie2.Id}, 1000),
                    ({uTop.Id}, 5000),
                    ({uNull.Id}, NULL);
                INSERT INTO np_test_user_dup_sort (id, user_id, sort_value) VALUES
                    (1, {uTop.Id}, 10),
                    (2, {uTop.Id}, 20);
                """,
                cancellationToken);

            using var mysqlRevision = provider.Name == "mysql" && provider is IDatabaseCacheRevisionProvider tracked
                ? tracked.CreateCacheRevision(connectionString)
                : null;
            var publicBefore = await publicRevision.ReadAsync(cancellationToken);
            var mysqlBefore = mysqlRevision is null ? 0 : await mysqlRevision.ReadAsync(cancellationToken);

            // DB01-DB05：EXISTS / NOT EXISTS / 多筛选 AND / 同模板不同参数无串用 / 重复投影不重复返回用户
            var vipTier = runTag + "-vip";
            var basicTier = runTag + "-basic";
            var vipPage = await users.QueryAsync(new UserQuery
            {
                RelationalFilters =
                [
                    new UserRelationalFilter($"SELECT user_id FROM np_test_user_memberships WHERE tier = {vipTier} AND is_active = {1}"),
                ],
                Order = UserOrder.IdAscending,
            }, cancellationToken);
            Assert.Equal([uTie1.Id, uTop.Id], vipPage.Items.Select(static u => u.Id));
            Assert.Equal(2, vipPage.Total);

            var nonVipInRun = await users.QueryAsync(new UserQuery
            {
                Search = runTag,
                RelationalFilters =
                [
                    new UserRelationalFilter($"SELECT user_id FROM np_test_user_memberships WHERE tier = {vipTier} AND is_active = {1}", Exclude: true),
                ],
                Order = UserOrder.IdAscending,
            }, cancellationToken);
            Assert.Equal([uNeg.Id, uZero.Id, uTie2.Id, uNull.Id, uMissing.Id], nonVipInRun.Items.Select(static u => u.Id));

            // 同一 SQL 模板 + 不同参数值连续组合（测试 EF Core 参数隔离，不与 basicTier 混淆）
            var bandPage = await users.QueryAsync(new UserQuery
            {
                Search = runTag,
                RelationalFilters =
                [
                    new UserRelationalFilter($"SELECT user_id FROM np_test_user_wallets WHERE balance_cents >= {0L}"),
                    new UserRelationalFilter($"SELECT user_id FROM np_test_user_wallets WHERE balance_cents <= {1000L}"),
                ],
                Order = UserOrder.IdAscending,
            }, cancellationToken);
            Assert.Equal([uZero.Id, uTie1.Id, uTie2.Id], bandPage.Items.Select(static u => u.Id));

            var emptyRel = await users.QueryAsync(new UserQuery
            {
                Search = runTag,
                RelationalFilters =
                [
                    new UserRelationalFilter($"SELECT user_id FROM np_test_user_memberships WHERE tier = {basicTier} AND is_active = {99}"),
                ],
            }, cancellationToken);
            Assert.Empty(emptyRel.Items);
            Assert.Equal(0, emptyRel.Total);

            // DB07-DB11：OrderByNumber 升序/倒序（负数/0/正数/NULL/缺失记录 + 同值按 UID 升序稳定分页）
            var walletOrderDesc = new UserNumericOrder($"SELECT user_id, balance_cents AS sort_value FROM np_test_user_wallets", Descending: true);
            var walletOrderAsc = new UserNumericOrder($"SELECT user_id, balance_cents AS sort_value FROM np_test_user_wallets", Descending: false);

            var asc1 = await users.QueryAsync(new UserQuery { Search = runTag, OrderByNumber = walletOrderAsc }.Paged(1, 3), cancellationToken);
            var asc2 = await users.QueryAsync(new UserQuery { Search = runTag, OrderByNumber = walletOrderAsc }.Paged(2, 3), cancellationToken);
            var asc3 = await users.QueryAsync(new UserQuery { Search = runTag, OrderByNumber = walletOrderAsc }.Paged(3, 3), cancellationToken);
            Assert.Equal(7, asc1.Total);
            Assert.Equal([uNeg.Id, uZero.Id, uTie1.Id, uTie2.Id, uTop.Id, uNull.Id, uMissing.Id],
                asc1.Items.Concat(asc2.Items).Concat(asc3.Items).Select(static u => u.Id));

            var desc1 = await users.QueryAsync(new UserQuery { Search = runTag, OrderByNumber = walletOrderDesc }.Paged(1, 3), cancellationToken);
            var desc2 = await users.QueryAsync(new UserQuery { Search = runTag, OrderByNumber = walletOrderDesc }.Paged(2, 3), cancellationToken);
            var desc3 = await users.QueryAsync(new UserQuery { Search = runTag, OrderByNumber = walletOrderDesc }.Paged(3, 3), cancellationToken);
            Assert.Equal([uTop.Id, uTie1.Id, uTie2.Id, uZero.Id, uNeg.Id, uNull.Id, uMissing.Id],
                desc1.Items.Concat(desc2.Items).Concat(desc3.Items).Select(static u => u.Id));

            // 筛选 + 数字排序组合：Total 只算筛选后的记录数
            var filteredSorted = await users.QueryAsync(new UserQuery
            {
                Search = runTag,
                RelationalFilters =
                [
                    new UserRelationalFilter($"SELECT user_id FROM np_test_user_memberships WHERE is_active = {1}"),
                ],
                OrderByNumber = walletOrderDesc,
            }.Paged(1, 2), cancellationToken);
            Assert.Equal(3, filteredSorted.Total);
            Assert.Equal([uTop.Id, uTie1.Id], filteredSorted.Items.Select(static u => u.Id));

            // 超出最后一页：直接返回空，不查多余记录
            var beyond = await users.QueryAsync(new UserQuery { Search = runTag, OrderByNumber = walletOrderDesc }.Paged(5, 3), cancellationToken);
            Assert.Empty(beyond.Items);
            Assert.Equal(7, beyond.Total);

            // DB13：排序投影违反 user_id 唯一契约时抛出 InvalidOperationException，绝不静默返回重复行
            await Assert.ThrowsAsync<InvalidOperationException>(() => users.QueryAsync(new UserQuery
            {
                Search = runTag,
                OrderByNumber = new UserNumericOrder($"SELECT user_id, sort_value FROM np_test_user_dup_sort", Descending: true),
            }, cancellationToken));

            // DB16-DB17：多角色与零角色统计正确且仅执行单次 GROUP BY 查询
            var allRoles = await roles.AllAsync(cancellationToken);
            IReadOnlyDictionary<long, int> roleCounts;
            using (var sqlCapture = SqlCommandCapture.Begin())
            {
                roleCounts = await users.CountByRoleAsync(allRoles, cancellationToken);
                Assert.Single(sqlCapture.Commands);
            }
            var totalCount = await users.CountAsync(new UserQuery(), cancellationToken);
            var editorRoleId = allRoles.Single(static r => r.Name == CoreRoles.Editor).Id;
            var authorRoleId = allRoles.Single(static r => r.Name == CoreRoles.Author).Id;
            var expectedEditor = await db.UserRoles.CountAsync(ur => ur.RoleId == editorRoleId, cancellationToken);
            var expectedAuthor = await db.UserRoles.CountAsync(ur => ur.RoleId == authorRoleId, cancellationToken);
            Assert.Equal(expectedEditor, roleCounts[editorRoleId]);
            Assert.Equal(expectedAuthor, roleCounts[authorRoleId]);
            Assert.True(totalCount >= 7);

            // DB18-DB19：关系查询不推进公开修订号与 MySQL 缓存修订号
            Assert.Equal(publicBefore, await publicRevision.ReadAsync(cancellationToken));
            if (mysqlRevision is not null)
            {
                Assert.Equal(mysqlBefore, await mysqlRevision.ReadAsync(cancellationToken));
            }

            // DB20：三库迁移均含 last_login_at / last_login_ip 与索引、LastLogin 排序 NULL 置尾，且登录记录不推进公开输出版本
            var schemaConnection = db.Database.GetDbConnection();
            var closeSchemaConn = schemaConnection.State != System.Data.ConnectionState.Open;
            if (closeSchemaConn)
            {
                await schemaConnection.OpenAsync(cancellationToken);
            }

            try
            {
                await using var schemaCmd = schemaConnection.CreateCommand();
                schemaCmd.CommandText = provider.Name switch
                {
                    "sqlite" => """
                        SELECT count(*) FROM sqlite_master
                        WHERE type = 'index' AND tbl_name = 'user_profiles' AND name = 'ix_user_profiles_last_login_at'
                        """,
                    "mysql" => """
                        SELECT count(*) FROM information_schema.statistics
                        WHERE table_schema = DATABASE() AND table_name = 'user_profiles' AND index_name = 'ix_user_profiles_last_login_at'
                        """,
                    "postgresql" => """
                        SELECT count(*) FROM pg_catalog.pg_indexes
                        WHERE schemaname = pg_catalog.current_schema() AND tablename = 'user_profiles' AND indexname = 'ix_user_profiles_last_login_at'
                        """,
                    _ => throw new NotSupportedException(provider.Name),
                };
                Assert.Equal(1L, Convert.ToInt64(await schemaCmd.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture));
            }
            finally
            {
                if (closeSchemaConn)
                {
                    await schemaConnection.CloseAsync();
                }
            }

            var loginBase = new DateTimeOffset(2026, 11, 17, 14, 21, 8, 123, 456, TimeSpan.Zero);
            Assert.Equal(1, await UserSignInService.RecordLastLoginAsync(db, uTop.Id, loginBase.AddMinutes(10), "2001:db8::99", cancellationToken));
            Assert.Equal(1, await UserSignInService.RecordLastLoginAsync(db, uTie1.Id, loginBase.AddMinutes(5), "203.0.113.10:8080", cancellationToken));
            Assert.Equal(1, await UserSignInService.RecordLastLoginAsync(db, uTie2.Id, loginBase.AddMinutes(5), "[2001:db8::2]:443", cancellationToken));

            var loginDescIds = (await users.QueryAsync(new UserQuery { Search = runTag, Order = UserOrder.LastLoginDescending }, cancellationToken)).Items.Select(static u => u.Id).ToArray();
            var loginAscIds = (await users.QueryAsync(new UserQuery { Search = runTag, Order = UserOrder.LastLoginAscending }, cancellationToken)).Items.Select(static u => u.Id).ToArray();
            Assert.Equal([uTop.Id, uTie2.Id, uTie1.Id], loginDescIds[..3]);
            Assert.Equal([uTie1.Id, uTie2.Id, uTop.Id], loginAscIds[..3]);
            Assert.Equal(publicBefore, await publicRevision.ReadAsync(cancellationToken));

            // DB21-DB30：三库 lockout_end 精度检查、永久锁定上界、非零偏移与亚秒向上整秒对齐及历史未启用锁定账号兼容
            if (provider.Name == "mysql")
            {
                var mysqlPrecisionConn = db.Database.GetDbConnection();
                var closePrecisionConn = mysqlPrecisionConn.State != System.Data.ConnectionState.Open;
                if (closePrecisionConn)
                {
                    await mysqlPrecisionConn.OpenAsync(cancellationToken);
                }

                try
                {
                    await using var precisionCmd = mysqlPrecisionConn.CreateCommand();
                    precisionCmd.CommandText = """
                        SELECT DATETIME_PRECISION FROM information_schema.COLUMNS
                        WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users' AND COLUMN_NAME = 'lockout_end'
                        """;
                    Assert.Equal(0L, Convert.ToInt64(await precisionCmd.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture));
                }
                finally
                {
                    if (closePrecisionConn)
                    {
                        await mysqlPrecisionConn.CloseAsync();
                    }
                }
            }

            var lockTime = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
            var lockFloor = new DateTimeOffset(lockTime.UtcTicks - (lockTime.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
            var permanent = new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero);
            (string Code, DateTimeOffset? Input, DateTimeOffset Expected)[] lockVectors =
            [
                ("DB21", null, permanent),
                ("DB22", DateTimeOffset.MaxValue, permanent),
                ("DB23", lockFloor.AddTicks(1), lockFloor.AddSeconds(1)),
                ("DB24", lockFloor.AddMilliseconds(200), lockFloor.AddSeconds(1)),
                ("DB25", lockFloor.AddTicks(TimeSpan.TicksPerSecond - 1), lockFloor.AddSeconds(1)),
                ("DB26", lockFloor.AddSeconds(1), lockFloor.AddSeconds(1)),
                ("DB27", lockFloor.AddMinutes(10).AddTicks(1_234_567), lockFloor.AddMinutes(10).AddSeconds(1)),
                ("DB28", lockFloor.AddMinutes(10).AddMilliseconds(123).ToOffset(TimeSpan.FromHours(8)), lockFloor.AddMinutes(10).AddSeconds(1)),
                ("DB29", new DateTimeOffset(9999, 12, 31, 23, 59, 58, TimeSpan.Zero).AddTicks(9_999_999), permanent),
                ("DB30", new DateTimeOffset(9999, 12, 31, 23, 59, 59, 500, TimeSpan.Zero), permanent),
            ];

            var stampBeforeLock = await db.Users.AsNoTracking().Where(u => u.Id == uTop.Id).Select(static u => u.SecurityStamp).SingleAsync(cancellationToken);
            var versionBeforeLock = uTop.Version;
            foreach (var vector in lockVectors)
            {
                await using (var lockScope = site.CreateScope())
                {
                    var scopedUsers = lockScope.ServiceProvider.GetRequiredService<IUserDirectory>();
                    Assert.True(await scopedUsers.LockAsync(uTop.Id, vector.Input, cancellationToken), vector.Code);
                }

                await using (var verifyScope = site.CreateScope())
                {
                    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                    var verifyUsers = verifyScope.ServiceProvider.GetRequiredService<IUserDirectory>();
                    var row = await verifyDb.Users.AsNoTracking().SingleAsync(u => u.Id == uTop.Id, cancellationToken);
                    Assert.NotNull(row.LockoutEnd);
                    Assert.Equal(vector.Expected, row.LockoutEnd);
                    Assert.Equal(TimeSpan.Zero, row.LockoutEnd!.Value.Offset);
                    Assert.Equal(0L, row.LockoutEnd.Value.Ticks % TimeSpan.TicksPerSecond);
                    Assert.Equal(stampBeforeLock, row.SecurityStamp);

                    var snapshot = (await verifyUsers.GetAsync(uTop.Id, cancellationToken))!;
                    Assert.True(snapshot.IsLockedOut, vector.Code);
                    Assert.Equal(vector.Expected, snapshot.LockoutEnd);
                    Assert.Equal(versionBeforeLock, snapshot.Version);
                }

                await using (var unlockScope = site.CreateScope())
                {
                    var scopedUsers = unlockScope.ServiceProvider.GetRequiredService<IUserDirectory>();
                    Assert.True(await scopedUsers.UnlockAsync(uTop.Id, cancellationToken), vector.Code);
                }

                await using (var verifyUnlockScope = site.CreateScope())
                {
                    var verifyDb = verifyUnlockScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                    var verifyUsers = verifyUnlockScope.ServiceProvider.GetRequiredService<IUserDirectory>();
                    var row = await verifyDb.Users.AsNoTracking().SingleAsync(u => u.Id == uTop.Id, cancellationToken);
                    Assert.Null(row.LockoutEnd);
                    Assert.Equal(0, row.AccessFailedCount);
                    var snapshot = (await verifyUsers.GetAsync(uTop.Id, cancellationToken))!;
                    Assert.False(snapshot.IsLockedOut, vector.Code);
                    Assert.Null(snapshot.LockoutEnd);
                }
            }

            // 历史 LockoutEnabled == false 账号在三库下可安全解锁并被 LockAsync 开启锁定；多次锁定解锁后仍可正常保存资料
            await db.Users.Where(u => u.Id == uZero.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(static u => u.LockoutEnabled, false).SetProperty(static u => u.AccessFailedCount, 2), cancellationToken);
            await using (var legacyScope = site.CreateScope())
            {
                var scopedUsers = legacyScope.ServiceProvider.GetRequiredService<IUserDirectory>();
                Assert.True(await scopedUsers.UnlockAsync(uZero.Id, cancellationToken));
                Assert.True(await scopedUsers.LockAsync(uZero.Id, lockFloor.AddMinutes(5), cancellationToken));
                Assert.True(await scopedUsers.UnlockAsync(uZero.Id, cancellationToken));
            }

            await using (var profileSaveScope = site.CreateScope())
            {
                var scopedUsers = profileSaveScope.ServiceProvider.GetRequiredService<IUserDirectory>();
                var currentTop = (await scopedUsers.GetAsync(uTop.Id, cancellationToken))!;
                var savedTop = await scopedUsers.SaveAsync(currentTop.ToDraft() with { Bio = "lock-cycle-ok" }, null, cancellationToken);
                Assert.False(savedTop.Vetoed);
                Assert.Equal("lock-cycle-ok", savedTop.User!.Bio);
            }
        }
        finally
        {
            var drop = new MigrationBuilder(db.Database.ProviderName);
            drop.DropTable("np_test_user_dup_sort");
            drop.DropTable("np_test_user_wallets");
            drop.DropTable("np_test_user_memberships");
            foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(drop.Operations))
            {
                await db.Database.ExecuteSqlRawAsync(command.CommandText, cancellationToken);
            }
        }
    }

    private sealed class SqlCommandCapture : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private static readonly AsyncLocal<SqlCommandCapture?> Active = new();
        private readonly SqlCommandCapture? _previous;
        private readonly List<IDisposable> _subscriptions = [];
        private readonly ConcurrentQueue<string> _commands = new();

        private SqlCommandCapture()
        {
            _previous = Active.Value;
            Active.Value = this;
        }

        public IEnumerable<string> Commands => _commands;

        public static SqlCommandCapture Begin()
        {
            var capture = new SqlCommandCapture();
            capture._subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(capture));
            return capture;
        }

        public void OnNext(DiagnosticListener value)
        {
            if (string.Equals(value.Name, DbLoggerCategory.Name, StringComparison.Ordinal))
            {
                _subscriptions.Add(value.Subscribe(this));
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (ReferenceEquals(Active.Value, this)
                && string.Equals(value.Key, RelationalEventId.CommandExecuting.Name, StringComparison.Ordinal)
                && value.Value is CommandEventData data)
            {
                _commands.Enqueue(data.Command.CommandText);
            }
        }

        public void OnError(Exception error) { }

        public void OnCompleted() { }

        public void Dispose()
        {
            if (ReferenceEquals(Active.Value, this))
            {
                Active.Value = _previous;
            }

            foreach (var sub in _subscriptions)
            {
                sub.Dispose();
            }
        }
    }

    private static async Task 邮件插件三库迁移日志与零缓存失效(
        TestSite site,
        DatabaseCacheRevision publicRevision,
        CancellationToken cancellationToken)
    {
        await using var scope = site.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MailerDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        Assert.Equal("netpress_mailer_", db.TablePrefix);
        Assert.Contains(await db.Database.GetAppliedMigrationsAsync(cancellationToken), static m => m.EndsWith("_Initial", StringComparison.Ordinal));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(cancellationToken));

        var revBefore = await publicRevision.ReadAsync(cancellationToken);
        var logService = scope.ServiceProvider.GetRequiredService<MailerLogService>();
        var settings = new MailerSettings { EnableLogging = true, StoreBodyInLogs = true };
        var msg = new MailMessage
        {
            From = new MailAddress("noreply@example.com", "Demo"),
            To = [new MailAddress("u@example.com")],
            Subject = $"三库日志验证-{Guid.NewGuid():N}",
            TextBody = "纯文本",
            HtmlBody = "<p>HTML</p>",
            Kind = "integration",
        };
        // 1. 多次即时测试（JobId 均为 null）在唯一索引下必须允许多行并存
        await logService.RecordDirectTestAsync(settings, msg, MailerIds.Providers.Resend, "Main", "rcpt-1", error: null, cancellationToken);
        await logService.RecordDirectTestAsync(settings, msg with { Subject = msg.Subject + "-2" }, MailerIds.Providers.Resend, "Main", "rcpt-2", error: null, cancellationToken);

        // 2. 乱序事件验证：同 JobId 先到达 OnSentAsync 后到达 OnQueuedAsync，必须保持唯一单行且状态不被降级
        const long outOfOrderJobId = 987654321;
        await logService.OnSentAsync(
            new MailSent(msg, "resend:Main") { JobId = outOfOrderJobId, ProviderMessageId = "re-order-1" },
            cancellationToken);
        await logService.OnQueuedAsync(new MailQueued(outOfOrderJobId, msg), cancellationToken);

        var jobRows = await db.Logs.AsNoTracking().Where(r => r.JobId == outOfOrderJobId).ToListAsync(cancellationToken);
        var singleJobRow = Assert.Single(jobRows);
        Assert.Equal(MailerIds.LogStatuses.Sent, singleJobRow.Status);
        Assert.Equal("re-order-1", singleJobRow.ProviderMessageId);

        // 3. 验证 SQL 投影摘要查询与 UTC 保留期边界清理（SQLite / MySQL / PostgreSQL 全通过）
        var oldRow = new MailerLogRow
        {
            OccurredAt = clock.GetUtcNow().AddDays(-35).UtcDateTime,
            Status = MailerIds.LogStatuses.Sent,
            Kind = "expired",
            Provider = MailerIds.Providers.Smtp,
            ConnectionName = "Old",
            FromAddress = "a@example.com",
            ToSummary = "b@example.com",
            Subject = "过期日志边界",
            RecipientsJson = "{}",
        };
        db.Logs.Add(oldRow);
        await db.SaveChangesAsync(cancellationToken);

        var summaries = await MailerApi.ProjectLogSummaries(
            db.Logs.AsNoTracking().Where(r => r.Subject == msg.Subject && r.JobId == null),
            cancellationToken);
        var summary = Assert.Single(summaries);
        Assert.True(summary.HasBody);
        Assert.True(summary.CanResend);
        Assert.Equal(MailerIds.LogStatuses.TestSent, summary.Status);

        var cutoff = clock.GetUtcNow().AddDays(-30).UtcDateTime;
        var pruned = await db.Logs.Where(r => r.OccurredAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        Assert.Equal(1, pruned);
        Assert.Equal(3, await db.Logs.CountAsync(cancellationToken));

        // 写邮件日志与清理绝不推进公开输出版本，避免误清前台页面缓存。
        Assert.Equal(revBefore, await publicRevision.ReadAsync(cancellationToken));
    }

    private static async Task 反垃圾三库迁移并发信誉与叶节点安全删除(
        TestSite site,
        DatabaseCacheRevision publicRevision,
        CancellationToken cancellationToken)
    {
        await using (var scope = site.CreateScope())
        {
            var antiSpamDb = scope.ServiceProvider.GetRequiredService<AntiSpamDbContext>();
            Assert.Equal("netpress_antispam_", antiSpamDb.TablePrefix);
            Assert.Contains(await antiSpamDb.Database.GetAppliedMigrationsAsync(cancellationToken), static m => m.EndsWith("_Initial", StringComparison.Ordinal));
            Assert.Empty(await antiSpamDb.Database.GetPendingMigrationsAsync(cancellationToken));

            var revBefore = await publicRevision.ReadAsync(cancellationToken);
            var keyHash = AntiSpamLexicon.Sha256Hex($"concurrent-rep-{Guid.NewGuid():N}");

            // 三库并发首次写入同一信誉键：唯一索引冲突应自愈合并，且绝对不推进公开输出版本。
            var tasks = Enumerable.Range(0, 3).Select(async _ =>
            {
                await using var concurrentScope = site.CreateScope();
                var rep = concurrentScope.ServiceProvider.GetRequiredService<AntiSpamReputationStore>();
                await rep.ApplyHumanFeedbackAsync(
                    [(AntiSpamIds.ReputationKinds.UrlDomain, keyHash, "concurrent-spam.example")],
                    markAsSpam: true,
                    0,
                    null,
                    cancellationToken);
            });
            await Task.WhenAll(tasks);

            var repRow = await antiSpamDb.Reputations.AsNoTracking()
                .SingleAsync(r => r.Kind == AntiSpamIds.ReputationKinds.UrlDomain && r.KeyHash == keyHash, cancellationToken);
            Assert.Equal(3, repRow.SpamEvents);
            Assert.Equal(revBefore, await publicRevision.ReadAsync(cancellationToken));
        }

        // 三库验证 IVersionedCommentStore：带子回复父垃圾跳过不删、叶节点原子删、版本过期抛冲突。
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            var versioned = scope.ServiceProvider.GetRequiredService<IVersionedCommentStore>();

            var post = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "三库评论叶节点验证",
                Slug = $"leaf-{Guid.NewGuid():N}",
                Status = ContentStatus.Published,
                CommentsOpen = true,
            }, cancellationToken)).Content!;

            var parent = (await comments.SaveAsync(new CommentDraft(post.Id)
            {
                AuthorName = "Parent",
                AuthorEmail = "p@example.test",
                Body = "父评论",
                Status = CommentStatus.Approved,
            }, cancellationToken)).Comment!;

            var child = (await comments.SaveAsync(new CommentDraft(post.Id)
            {
                ParentId = parent.Id,
                AuthorName = "Child",
                AuthorEmail = "c@example.test",
                Body = "子回复",
                Status = CommentStatus.Approved,
            }, cancellationToken)).Comment!;

            var spammedParent = await versioned.SetStatusVersionAsync(
                parent.Id, parent.Version, CommentStatus.Spam, CommentStatus.Approved, CommentChangeOrigin.Manual, cancellationToken);
            Assert.Equal(CommentStatus.Spam, spammedParent.Status);

            // 旧版本号冲突检查
            await Assert.ThrowsAsync<ContentConflictException>(() =>
                versioned.SetStatusVersionAsync(parent.Id, parent.Version, CommentStatus.Pending, CommentStatus.Spam, CommentChangeOrigin.Automation, cancellationToken));

            // 有子回复的父垃圾传 leafOnly=true 必须跳过返回 false，保留子回复
            Assert.False(await versioned.DeleteVersionAsync(spammedParent.Id, spammedParent.Version, CommentStatus.Spam, leafOnly: true, cancellationToken));
            Assert.NotNull(await comments.GetAsync(child.Id, cancellationToken));

            // 先把子回复改垃圾再按叶节点删除，随后父节点成为叶节点也可安全删除
            var spammedChild = await versioned.SetStatusVersionAsync(
                child.Id, child.Version, CommentStatus.Spam, CommentStatus.Approved, CommentChangeOrigin.Automation, cancellationToken);
            Assert.True(await versioned.DeleteVersionAsync(spammedChild.Id, spammedChild.Version, CommentStatus.Spam, leafOnly: true, cancellationToken));
            Assert.True(await versioned.DeleteVersionAsync(spammedParent.Id, spammedParent.Version, CommentStatus.Spam, leafOnly: true, cancellationToken));
        }
    }

    private static async Task 插件模型公开修订声明与双向升级(
        IDatabaseProvider provider,
        string connectionString,
        DbContext existingDb,
        DatabaseCacheRevision publicRevision,
        DatabaseCacheRevision secondReader,
        CancellationToken cancellationToken)
    {
        await existingDb.Database.ExecuteSqlRawAsync("""
            CREATE TABLE np_rev_probe_items (
                id BIGINT NOT NULL PRIMARY KEY,
                title VARCHAR(100) NOT NULL,
                hits BIGINT NOT NULL,
                last_ping BIGINT NOT NULL
            )
            """, cancellationToken);
        await existingDb.Database.ExecuteSqlRawAsync("""
            CREATE TABLE np_rev_probe_logs (
                id BIGINT NOT NULL PRIMARY KEY,
                message VARCHAR(100) NOT NULL
            )
            """, cancellationToken);

        DbContextOptions<RevisionProbeDbContext> CreateOptions(string migrationsHistorySuffix)
        {
            var builder = new DbContextOptionsBuilder<RevisionProbeDbContext>();
            provider.Configure(builder, connectionString, "__efmigrations_np_rev_probe_" + migrationsHistorySuffix, typeof(DatabaseAssertions).Assembly);
            // 每次使用独立 EF 内部服务容器，确保不同模型排除配置互不缓存串味。
            builder.EnableServiceProviderCaching(false);
            return builder.Options;
        }

        // 1. 干净安装：表级排除 logs、列级排除 items.hits；写入 logs 与仅修改 hits 不推进公开版本，改其他列推进。
        await using (var stage1 = new RevisionProbeDbContext(CreateOptions("s1"), excludeLogs: true, excludeHits: true, excludeLastPing: false))
        {
            await provider.MigrateAsync(stage1, cancellationToken);
            var afterStage1 = await publicRevision.ReadAsync(cancellationToken);
            // 重复迁移幂等，不重复重建触发器也不推进版本。
            await provider.MigrateAsync(stage1, cancellationToken);
            Assert.Equal(afterStage1, await publicRevision.ReadAsync(cancellationToken));

            await stage1.Database.ExecuteSqlRawAsync("INSERT INTO np_rev_probe_logs (id, message) VALUES (1, 'hit')", cancellationToken);
            Assert.Equal(afterStage1, await publicRevision.ReadAsync(cancellationToken));
            Assert.Equal(afterStage1, await secondReader.ReadAsync(cancellationToken));

            await stage1.Database.ExecuteSqlRawAsync("INSERT INTO np_rev_probe_items (id, title, hits, last_ping) VALUES (1, 'v1', 0, 10)", cancellationToken);
            var afterInsert = await publicRevision.ReadAsync(cancellationToken);
            Assert.True(afterInsert > afterStage1);

            await stage1.Database.ExecuteSqlRawAsync("UPDATE np_rev_probe_items SET hits = 1 WHERE id = 1", cancellationToken);
            Assert.Equal(afterInsert, await publicRevision.ReadAsync(cancellationToken));
            Assert.Equal(afterInsert, await secondReader.ReadAsync(cancellationToken));

            await stage1.Database.ExecuteSqlRawAsync("UPDATE np_rev_probe_items SET last_ping = 20 WHERE id = 1", cancellationToken);
            var afterPing = await publicRevision.ReadAsync(cancellationToken);
            Assert.True(afterPing > afterInsert);
        }

        // 2. 排除列集合变更：新增排除 last_ping，仅改 last_ping 不再推进，改 title 仍推进。
        await using (var stage2 = new RevisionProbeDbContext(CreateOptions("s2"), excludeLogs: true, excludeHits: true, excludeLastPing: true))
        {
            await provider.MigrateAsync(stage2, cancellationToken);
            var afterStage2 = await publicRevision.ReadAsync(cancellationToken);
            await provider.MigrateAsync(stage2, cancellationToken);
            Assert.Equal(afterStage2, await publicRevision.ReadAsync(cancellationToken));

            await stage2.Database.ExecuteSqlRawAsync("UPDATE np_rev_probe_items SET hits = 2, last_ping = 30 WHERE id = 1", cancellationToken);
            Assert.Equal(afterStage2, await publicRevision.ReadAsync(cancellationToken));

            await stage2.Database.ExecuteSqlRawAsync("UPDATE np_rev_probe_items SET title = 'v2' WHERE id = 1", cancellationToken);
            var afterTitle = await publicRevision.ReadAsync(cancellationToken);
            Assert.True(afterTitle > afterStage2);
        }

        // 3. 反向升级：取消 logs 表级排除并取消 items 所有列级排除，恢复全表全列追踪，不残留旧条件触发器。
        await using (var stage3 = new RevisionProbeDbContext(CreateOptions("s3"), excludeLogs: false, excludeHits: false, excludeLastPing: false))
        {
            await provider.MigrateAsync(stage3, cancellationToken);
            var afterStage3 = await publicRevision.ReadAsync(cancellationToken);
            await provider.MigrateAsync(stage3, cancellationToken);
            Assert.Equal(afterStage3, await publicRevision.ReadAsync(cancellationToken));

            await stage3.Database.ExecuteSqlRawAsync("INSERT INTO np_rev_probe_logs (id, message) VALUES (2, 'tracked')", cancellationToken);
            var afterLogInsert = await publicRevision.ReadAsync(cancellationToken);
            Assert.True(afterLogInsert > afterStage3);

            await stage3.Database.ExecuteSqlRawAsync("UPDATE np_rev_probe_items SET hits = 3 WHERE id = 1", cancellationToken);
            var afterHitUpdate = await publicRevision.ReadAsync(cancellationToken);
            Assert.True(afterHitUpdate > afterLogInsert);
            Assert.Equal(afterHitUpdate, await secondReader.ReadAsync(cancellationToken));
        }
    }

    private sealed class RevisionProbeItem
    {
        public long Id { get; set; }
        public string Title { get; set; } = "";
        public long Hits { get; set; }
        public long LastPing { get; set; }
    }

    private sealed class RevisionProbeLog
    {
        public long Id { get; set; }
        public string Message { get; set; } = "";
    }

    private sealed class RevisionProbeDbContext(
        DbContextOptions<RevisionProbeDbContext> options,
        bool excludeLogs,
        bool excludeHits,
        bool excludeLastPing) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var items = modelBuilder.Entity<RevisionProbeItem>();
            items.ToTable("np_rev_probe_items");
            items.HasKey(static x => x.Id);
            items.Property(static x => x.Id).HasColumnName("id");
            items.Property(static x => x.Title).HasColumnName("title");
            var hits = items.Property(static x => x.Hits).HasColumnName("hits");
            if (excludeHits)
                hits.ExcludeFromPublicOutputRevision();
            var lastPing = items.Property(static x => x.LastPing).HasColumnName("last_ping");
            if (excludeLastPing)
                lastPing.ExcludeFromPublicOutputRevision();

            var logs = modelBuilder.Entity<RevisionProbeLog>();
            logs.ToTable("np_rev_probe_logs");
            logs.HasKey(static x => x.Id);
            logs.Property(static x => x.Id).HasColumnName("id");
            logs.Property(static x => x.Message).HasColumnName("message");
            if (excludeLogs)
                logs.ExcludeFromPublicOutputRevision();
        }
    }

    private static async Task 公开输出版本只在业务事务提交后前进(
        IDatabaseProvider provider,
        NetPressDbContext core,
        EventsDbContext plugin,
        DatabaseCacheRevision revision,
        DatabaseCacheRevision secondReader,
        CancellationToken cancellationToken)
    {
        // 1. 新装站点零缓存版本触发器，SQLite FTS5 全文触发器保持完整。
        await AssertZeroLegacyCacheTriggersAsync(provider, core, cancellationToken);

        var initial = await revision.ReadAsync(cancellationToken);
        Assert.True(initial >= 1);
        Assert.Equal(initial, await secondReader.ReadAsync(cancellationToken));

        // 重复迁移幂等，零写入也不推进版本号。
        await provider.MigrateAsync(core, cancellationToken);
        await provider.MigrateAsync(plugin, cancellationToken);
        Assert.Equal(initial, await revision.ReadAsync(cancellationToken));

        // 2. 显式事务首次 CommitAsync 取消后重试提交：待推状态不得丢失，业务行与版本号一同生效。
        var cancelKey = $"commit-cancel-{Guid.NewGuid():N}";
        await using (var cancelTx = await core.Database.BeginTransactionAsync(cancellationToken))
        {
            core.Settings.Add(new SettingRecord { Key = cancelKey, Owner = cancelKey, Value = "{}" });
            await core.SaveChangesAsync(cancellationToken);

            using var preCanceled = new CancellationTokenSource();
            await preCanceled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelTx.CommitAsync(preCanceled.Token));

            await cancelTx.CommitAsync(cancellationToken);
        }

        var afterCancelRetry = await revision.ReadPageVersionAsync(cancellationToken);
        Assert.True(afterCancelRetry.Revision > initial);
        Assert.Equal(afterCancelRetry.Revision, afterCancelRetry.ImmediateRevision);
        Assert.True(await core.Settings.AsNoTracking().AnyAsync(s => s.Key == cancelKey, cancellationToken));
        initial = afterCancelRetry.Revision;

        // 3. 外层显式事务：先成功保存普通编辑（Editorial），再做一次 Strict 写入并回滚到保存点，最终提交时仅 revision 递增、严格边界不变。
        var time = TimeProvider.System.GetUtcNow().UtcDateTime;
        var editablePost = new ContentRecord
        {
            Uid = Guid.CreateVersion7(),
            Type = "post",
            Status = ContentStatus.Published,
            Slug = $"editorial-probe-{Guid.NewGuid():N}",
            Title = "普通编辑初稿",
            Body = """{"v":1,"blocks":[]}""",
            Fields = "{}",
            Locale = "zh-CN",
            CreatedAt = time,
            UpdatedAt = time,
            Version = 1,
        };
        core.Contents.Add(editablePost);
        await core.SaveChangesAsync(cancellationToken);

        var beforeEditorial = await revision.ReadPageVersionAsync(cancellationToken);
        Assert.Equal(beforeEditorial.Revision, beforeEditorial.ImmediateRevision);

        await using (var tx = await core.Database.BeginTransactionAsync(cancellationToken))
        {
            editablePost.Title = "普通编辑修改标题";
            await core.SaveChangesAsync(cancellationToken);

            // 提交前第二连接看不到本次写入。
            Assert.Equal(beforeEditorial.Revision, await secondReader.ReadAsync(cancellationToken));

            await tx.CreateSavepointAsync("sp_strict_rollback", cancellationToken);
            var rolledBackKey = $"sp-rollback-{Guid.NewGuid():N}";
            core.Settings.Add(new SettingRecord { Key = rolledBackKey, Owner = rolledBackKey, Value = "{}" });
            await core.SaveChangesAsync(cancellationToken);
            await tx.RollbackToSavepointAsync("sp_strict_rollback", cancellationToken);
            await tx.ReleaseSavepointAsync("sp_strict_rollback", cancellationToken);
            core.ChangeTracker.Clear();

            await tx.CommitAsync(cancellationToken);
        }

        var afterEditorial = await revision.ReadPageVersionAsync(cancellationToken);
        Assert.Equal(beforeEditorial.Revision + 1, afterEditorial.Revision);
        Assert.Equal(beforeEditorial.ImmediateRevision, afterEditorial.ImmediateRevision);

        // 3b. AsNoTracking 脱离跟踪的已发布文章改 slug 后重附 Update，必须严格推进（不得误降为 Editorial）。
        var detachedPost = await core.Contents.AsNoTracking().SingleAsync(c => c.Id == editablePost.Id, cancellationToken);
        detachedPost.Slug = $"detached-slug-{Guid.NewGuid():N}";
        core.Contents.Update(detachedPost);
        await core.SaveChangesAsync(cancellationToken);
        core.ChangeTracker.Clear();
        var afterDetachedSlug = await revision.ReadPageVersionAsync(cancellationToken);
        Assert.True(afterDetachedSlug.Revision > afterEditorial.Revision);
        Assert.Equal(afterDetachedSlug.Revision, afterDetachedSlug.ImmediateRevision);

        // 3c. 单表 UPDATE 参数名含 @limit 时不得截断 SET 解析而遗漏公开列。
        var probeUser = new UserRecord
        {
            UserName = $"paramprobe-{Guid.NewGuid():N}",
            NormalizedUserName = $"PARAMPROBE-{Guid.NewGuid():N}",
            Email = "old@example.test",
            NormalizedEmail = "OLD@EXAMPLE.TEST",
            SecurityStamp = Guid.NewGuid().ToString("N"),
            ConcurrencyStamp = Guid.NewGuid().ToString("N"),
        };
        core.Users.Add(probeUser);
        await core.SaveChangesAsync(cancellationToken);
        var beforeParamUpdate = await revision.ReadPageVersionAsync(cancellationToken);
        await using (var paramProto = core.Database.GetDbConnection().CreateCommand())
        {
            var limitParam = paramProto.CreateParameter();
            limitParam.ParameterName = "@limit";
            limitParam.Value = 2;
            var mailParam = paramProto.CreateParameter();
            mailParam.ParameterName = "@mail";
            mailParam.Value = "new@example.test";
            var idParam = paramProto.CreateParameter();
            idParam.ParameterName = "@id";
            idParam.Value = probeUser.Id;
            Assert.Equal(1, await core.Database.ExecuteSqlRawAsync(
                "UPDATE users SET access_failed_count = @limit, email = @mail WHERE id = @id",
                [limitParam, mailParam, idParam],
                cancellationToken));
        }
        var afterParamUpdate = await revision.ReadPageVersionAsync(cancellationToken);
        Assert.True(afterParamUpdate.Revision > beforeParamUpdate.Revision);
        Assert.Equal(afterParamUpdate.Revision, afterParamUpdate.ImmediateRevision);

        // 3d. 禁止通过 SqlQuery 读取接口执行写语句。
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            core.Database.SqlQueryRaw<long>("UPDATE settings SET value = 'x' WHERE key = '__never__'").ToListAsync(cancellationToken));

        // 4. 独立 SaveChanges 发生版本写失败时：业务行不得提交、CurrentTransaction 必须清空、实体仍保持可重试状态。
        var retryKey = $"retry-version-{Guid.NewGuid():N}";
        var retrySetting = new SettingRecord { Key = retryKey, Owner = retryKey, Value = """{"v":1}""" };
        core.Settings.Add(retrySetting);

        // 临时将 id=1 改为 id=99 制造版本表 0 行命中异常，测试完立即恢复。
        await core.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var moveCmd = core.Database.GetDbConnection().CreateCommand();
            moveCmd.CommandText = $"UPDATE {PublicOutputRevisionTables.Name} SET id = 99 WHERE id = 1";
            Assert.Equal(1, await moveCmd.ExecuteNonQueryAsync(cancellationToken));

            await Assert.ThrowsAsync<InvalidOperationException>(() => core.SaveChangesAsync(cancellationToken));
            Assert.Null(core.Database.CurrentTransaction);
            Assert.Equal(EntityState.Added, core.Entry(retrySetting).State);
            Assert.False(await core.Settings.AsNoTracking().AnyAsync(s => s.Key == retryKey, cancellationToken));

            moveCmd.CommandText = $"UPDATE {PublicOutputRevisionTables.Name} SET id = 1 WHERE id = 99";
            Assert.Equal(1, await moveCmd.ExecuteNonQueryAsync(cancellationToken));
        }
        finally
        {
            await core.Database.CloseConnectionAsync();
        }

        await core.SaveChangesAsync(cancellationToken);
        Assert.True(await core.Settings.AsNoTracking().AnyAsync(s => s.Key == retryKey, cancellationToken));
        initial = await revision.ReadAsync(cancellationToken);

        // 5. 独立 SaveChanges 发生并发异常（DbUpdateConcurrencyException）时不得泄漏事务，同上下文可重读重试。
        var reloaded = await core.Contents.SingleAsync(c => c.Id == editablePost.Id, cancellationToken);
        var staleVersion = reloaded.Version;
        await core.Contents.Where(c => c.Id == editablePost.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(static c => c.Version, staleVersion + 1), cancellationToken);
        reloaded.Title = "并发冲突标题";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => core.SaveChangesAsync(cancellationToken));
        Assert.Null(core.Database.CurrentTransaction);
        await core.Entry(reloaded).ReloadAsync(cancellationToken);
        reloaded.Title = "并发重试成功标题";
        await core.SaveChangesAsync(cancellationToken);
        Assert.Null(core.Database.CurrentTransaction);
        initial = await revision.ReadAsync(cancellationToken);

        using var allWrites = provider.Name == "mysql" && provider is IDatabaseCacheRevisionProvider tracked
            ? tracked.CreateCacheRevision(core.Database.GetConnectionString()!)
            : null;
        var beforeMaintenance = allWrites is null ? 0 : await allWrites.ReadAsync(cancellationToken);
        core.Jobs.Add(new JobRecord
        {
            PluginId = "netpress.test",
            Type = "revision-probe",
            Payload = "{}",
            Status = JobStatus.Pending,
            MaxAttempts = 1,
            CreatedAt = time,
            RunAt = time,
        });
        core.AuditLog.Add(new AuditRecord
        {
            UserName = "",
            Action = "revision-probe",
            ObjectType = "cache",
            Summary = "运维写入不失效公开输出与对象缓存",
            At = time,
        });
        await core.SaveChangesAsync(cancellationToken);
        Assert.Equal(initial, await revision.ReadAsync(cancellationToken));
        Assert.Equal(initial, await secondReader.ReadAsync(cancellationToken));
        if (allWrites is not null)
            Assert.Equal(beforeMaintenance, await allWrites.ReadAsync(cancellationToken));

        // 私有草稿创建/编辑与历史修订表 content_revisions 不推进公开输出版本；
        // MySQL 通用缓存版本仍追踪 contents 写，不追踪纯运维表 content_revisions。
        var allWritesBeforeDraft = allWrites is null ? 0 : await allWrites.ReadAsync(cancellationToken);
        var ownerPost = new ContentRecord
        {
            Uid = Guid.CreateVersion7(),
            Type = "post",
            Status = ContentStatus.Draft,
            Slug = $"rev-probe-{Guid.NewGuid():N}",
            Title = "修订版本探针",
            Body = """{"blocks":[]}""",
            Fields = "{}",
            CustomFields = "{}",
            Locale = "zh-CN",
            CreatedAt = time,
            UpdatedAt = time,
            Version = 1,
        };
        core.Contents.Add(ownerPost);
        await core.SaveChangesAsync(cancellationToken);
        Assert.Equal(initial, await revision.ReadAsync(cancellationToken));
        Assert.Equal(initial, await secondReader.ReadAsync(cancellationToken));
        if (allWrites is not null)
            Assert.True(await allWrites.ReadAsync(cancellationToken) > allWritesBeforeDraft);

        // 受跟踪草稿原地改为待审仍不推进公开输出版本。
        ownerPost.Status = ContentStatus.Pending;
        ownerPost.Title = "修订版本探针（待审）";
        await core.SaveChangesAsync(cancellationToken);
        Assert.Equal(initial, await revision.ReadAsync(cancellationToken));

        // 脱离跟踪的草稿 Update 必须按严格边界兜底（无法证实原状态非已发布）。
        var detachedDraft = await core.Contents.AsNoTracking().SingleAsync(c => c.Id == ownerPost.Id, cancellationToken);
        detachedDraft.Title = "游离草稿更新";
        core.ChangeTracker.Clear();
        core.Contents.Update(detachedDraft);
        await core.SaveChangesAsync(cancellationToken);
        core.ChangeTracker.Clear();
        var afterDetachedDraft = await revision.ReadPageVersionAsync(cancellationToken);
        Assert.True(afterDetachedDraft.Revision > initial);
        Assert.Equal(afterDetachedDraft.Revision, afterDetachedDraft.ImmediateRevision);

        // 历史修订表 content_revisions 既不推进公开输出版本，也不推进 MySQL 通用缓存版本。
        var revAfterPost = afterDetachedDraft.Revision;
        var allWritesBeforeRevision = allWrites is null ? 0 : await allWrites.ReadAsync(cancellationToken);
        core.ContentRevisions.Add(new ContentRevisionRecord
        {
            ContentId = ownerPost.Id,
            Kind = "manual",
            Title = ownerPost.Title,
            Body = ownerPost.Body,
            Fields = ownerPost.Fields,
            CustomFields = ownerPost.CustomFields,
            CreatedAt = time,
        });
        await core.SaveChangesAsync(cancellationToken);
        Assert.Equal(revAfterPost, await revision.ReadAsync(cancellationToken));
        Assert.Equal(revAfterPost, await secondReader.ReadAsync(cancellationToken));
        if (allWrites is not null)
            Assert.Equal(allWritesBeforeRevision, await allWrites.ReadAsync(cancellationToken));

        // 草稿硬删必须严格推进（防止孤儿附件暴露）。
        var trackedDraft = await core.Contents.SingleAsync(c => c.Id == ownerPost.Id, cancellationToken);
        core.Contents.Remove(trackedDraft);
        await core.SaveChangesAsync(cancellationToken);
        var afterDeleteDraft = await revision.ReadPageVersionAsync(cancellationToken);
        Assert.True(afterDeleteDraft.Revision > revAfterPost);
        Assert.Equal(afterDeleteDraft.Revision, afterDeleteDraft.ImmediateRevision);
        initial = afterDeleteDraft.Revision;

        var marker = $"revision-probe-{Guid.NewGuid():N}";
        core.Settings.Add(new SettingRecord { Key = marker, Owner = marker, Value = "{}" });
        await core.SaveChangesAsync(cancellationToken);
        var inserted = await revision.ReadAsync(cancellationToken);
        Assert.True(inserted > initial);
        Assert.Equal(inserted, await secondReader.ReadAsync(cancellationToken));

        var newOwner = marker + "-changed";
        await using (var transaction = await core.Database.BeginTransactionAsync(cancellationToken))
        {
            Assert.Equal(1, await core.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE settings SET owner = {newOwner} WHERE owner = {marker}", cancellationToken));
            Assert.Equal(inserted, await secondReader.ReadAsync(cancellationToken));
            await transaction.CommitAsync(cancellationToken);
        }
        var committed = await revision.ReadAsync(cancellationToken);
        Assert.True(committed > inserted);
        Assert.Equal(committed, await secondReader.ReadAsync(cancellationToken));

        // 评论表公开输出条件：插入 pending/spam 与非公开状态间更新均不推进公开版本；仅进出 approved 才推进。
        var owner = new ContentRecord
        {
            Uid = Guid.NewGuid(),
            Type = "post",
            Status = ContentStatus.Published,
            Locale = "zh-CN",
            Slug = $"comment-rev-{Guid.NewGuid():N}",
            Title = "评论版本探针",
            Body = """{"v":1,"blocks":[]}""",
            Fields = "{}",
        };
        core.Contents.Add(owner);
        await core.SaveChangesAsync(cancellationToken);
        var beforeComments = await revision.ReadAsync(cancellationToken);

        var spamComment = new CommentRecord
        {
            ContentId = owner.Id,
            AuthorName = "SpamProbe",
            AuthorEmail = "spam@example.test",
            Body = "spam body",
            Status = CommentStatus.Pending,
            Fields = "{}",
        };
        core.Comments.Add(spamComment);
        await core.SaveChangesAsync(cancellationToken);
        Assert.Equal(beforeComments, await revision.ReadAsync(cancellationToken));

        spamComment.Status = CommentStatus.Spam;
        await core.SaveChangesAsync(cancellationToken);
        Assert.Equal(beforeComments, await revision.ReadAsync(cancellationToken));

        spamComment.Status = CommentStatus.Approved;
        await core.SaveChangesAsync(cancellationToken);
        var afterApprove = await revision.ReadAsync(cancellationToken);
        Assert.True(afterApprove > beforeComments);
    }

    private static async Task AssertZeroLegacyCacheTriggersAsync(
        IDatabaseProvider provider,
        NetPressDbContext core,
        CancellationToken cancellationToken)
    {
        await core.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var cmd = core.Database.GetDbConnection().CreateCommand();
            if (provider.Name == "sqlite")
            {
                cmd.CommandText = "SELECT name FROM main.sqlite_master WHERE type = 'trigger'";
                var triggers = new List<string>();
                await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                        triggers.Add(reader.GetString(0));
                }

                Assert.DoesNotContain(triggers, static t => t.StartsWith("np_public_", StringComparison.OrdinalIgnoreCase));
                Assert.Contains("np_search_fts_ai", triggers);
                Assert.Contains("np_search_fts_ad", triggers);
                Assert.Contains("np_search_fts_au", triggers);
            }
            else if (provider.Name == "mysql")
            {
                cmd.CommandText = "SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = DATABASE()";
                var triggers = new List<string>();
                await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                        triggers.Add(reader.GetString(0));
                }

                Assert.DoesNotContain(triggers, static t => t.StartsWith("np_public_", StringComparison.OrdinalIgnoreCase) || t.StartsWith("np_cache_", StringComparison.OrdinalIgnoreCase));
            }
            else if (provider.Name == "postgresql")
            {
                cmd.CommandText = """
                    SELECT count(*)
                    FROM pg_catalog.pg_proc p
                    JOIN pg_catalog.pg_namespace pn ON pn.oid = p.pronamespace
                    WHERE pn.nspname = pg_catalog.current_schema()
                      AND p.proname IN ('__netpress_bump_public_output_revision', '__netpress_bump_editorial_revision')
                    """;
                Assert.Equal(0L, Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture));
            }
        }
        finally
        {
            await core.Database.CloseConnectionAsync();
        }
    }

    public static async Task 站点描述存储往返(IDatabaseProvider provider, string connectionString, CancellationToken cancellationToken)
    {
        var services = new ServiceCollection().AddNetPressData(provider, connectionString).BuildServiceProvider(validateScopes: true);
        await using (services)
        {
            await using (var scope = services.CreateAsyncScope())
            {
                await provider.MigrateAsync(scope.ServiceProvider.GetRequiredService<NetPressDbContext>(), cancellationToken);
            }

            var store = services.GetRequiredService<IShellDescriptorStore>();
            var current = await store.GetVersionAsync(cancellationToken) ?? 0;
            var next = new ShellDescriptor
            {
                Version = current + 1,
                Plugins = [new PluginRef("netpress.posts", SemanticVersion.Parse("0.1.0")), new PluginRef("acme.events", SemanticVersion.Parse("1.2.0-beta.1"))],
                Theme = "aurora",
            };

            await store.SaveAsync(next, cancellationToken);

            var loaded = await store.LoadAsync(cancellationToken);
            Assert.NotNull(loaded);
            Assert.Equal(next.Version, loaded.Version);
            Assert.Equal(next.Plugins, loaded.Plugins);
            Assert.Equal("aurora", loaded.Theme);
            Assert.Equal(next.Version, await store.GetVersionAsync(cancellationToken));

            // 版本号必须连续：重复保存同一版本、跳号都是冲突
            var conflict = await Assert.ThrowsAsync<ShellDescriptorConflictException>(() => store.SaveAsync(next, cancellationToken));
            Assert.Equal(next.Version, conflict.Actual);
            await Assert.ThrowsAsync<ShellDescriptorConflictException>(() => store.SaveAsync(next with { Version = next.Version + 2 }, cancellationToken));

            await store.SaveAsync(next with { Version = next.Version + 1, Theme = null, Plugins = [] }, cancellationToken);
            var headless = await store.LoadAsync(cancellationToken);
            Assert.NotNull(headless);
            Assert.Null(headless.Theme);
            Assert.Empty(headless.Plugins);
        }
    }

    public static async Task 迁移后能读写设置与站点描述(IDatabaseProvider provider, string connectionString, CancellationToken cancellationToken)
    {
        var services = new ServiceCollection().AddNetPressData(provider, connectionString).BuildServiceProvider(validateScopes: true);
        await using (services)
        {
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                Assert.Same(provider.Features, scope.ServiceProvider.GetRequiredService<IDatabaseFeatures>());

                await provider.MigrateAsync(db, cancellationToken);

                Assert.Contains(await db.Database.GetAppliedMigrationsAsync(cancellationToken), static m => m.EndsWith("_Initial", StringComparison.Ordinal));
                Assert.Empty(await db.Database.GetPendingMigrationsAsync(cancellationToken));
                string[] coreTables = ["access_tokens", "audit_log", "comments", "content_field_index", "content_revisions", "content_slug_history", "content_terms", "contents", "jobs", "media_files", "menu_items", "menus", "oauth_applications", "oauth_authorizations", "oauth_scopes", "oauth_tokens", "plugin_documents", "plugin_package_generations", "plugin_packages", "plugin_states", "role_claims", "roles", "search_documents", "settings", "shell_descriptors", "sites", "term_field_index", "terms", "theme_package_generations", "theme_regions", "theme_templates", "user_claims", "user_logins", "user_profiles", "user_roles", "user_tokens", "users"];
                string[] expectedTables = provider.Name == "mysql" ? ["__netpress_time_zone_intervals", .. coreTables] : coreTables;
                Assert.Equal(expectedTables, db.Model.GetEntityTypes().Where(static e => !e.IsOwned()).Select(static e => e.GetTableName()).Distinct().Order(StringComparer.Ordinal));
                Assert.Equal("primary_url", db.Model.FindEntityType(typeof(SiteRecord))!.FindProperty(nameof(SiteRecord.PrimaryUrl))!.GetColumnName());

                var site = new SiteRecord
                {
                    Uid = Guid.CreateVersion7(),
                    Name = "测试站",
                    PrimaryUrl = "https://example.test",
                    Locale = "zh-CN",
                    TimeZone = "Asia/Shanghai",
                };
                db.Sites.Add(site);
                db.Settings.Add(new SettingRecord { Key = "netpress.general", Value = """{"title":"NetPress"}""" });
                db.ShellDescriptors.Add(new ShellDescriptorRecord { Version = 1, Plugins = """[{"id":"netpress.posts","version":"0.1.0"}]""", Theme = "aurora" });
                await db.SaveChangesAsync(cancellationToken);

                Assert.True(site.Id > 0);
                Assert.Equal(0, site.Version);
                Assert.Equal(DateTimeKind.Utc, site.CreatedAt.Kind);
                Assert.Equal(site.CreatedAt, site.UpdatedAt);
            }

            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();

                var setting = await db.Settings.SingleAsync(s => s.Key == "netpress.general", cancellationToken);
                using (var json = JsonDocument.Parse(setting.Value))
                {
                    Assert.Equal("NetPress", json.RootElement.GetProperty("title").GetString());
                }

                Assert.Equal(DateTimeKind.Utc, setting.CreatedAt.Kind);
                Assert.Null(setting.Owner);

                setting.Value = """{"title":"NetPress 2"}""";
                await db.SaveChangesAsync(cancellationToken);
                Assert.Equal(1, setting.Version);
                Assert.True(setting.UpdatedAt >= setting.CreatedAt);

                var descriptor = await db.ShellDescriptors.SingleAsync(cancellationToken);
                Assert.Equal(ShellDescriptorRecord.SingletonId, descriptor.Id);
                Assert.Equal("aurora", descriptor.Theme);
                Assert.Equal(1, descriptor.Version);
                using var plugins = JsonDocument.Parse(descriptor.Plugins);
                Assert.Equal("netpress.posts", plugins.RootElement[0].GetProperty("id").GetString());

                Assert.Equal("测试站", (await db.Sites.SingleAsync(cancellationToken)).Name);
            }

            // 乐观并发：两个上下文改同一行，后保存者得到冲突而不是静默覆盖
            await using (var first = services.CreateAsyncScope())
            await using (var second = services.CreateAsyncScope())
            {
                var db1 = first.ServiceProvider.GetRequiredService<NetPressDbContext>();
                var db2 = second.ServiceProvider.GetRequiredService<NetPressDbContext>();
                var s1 = await db1.Settings.SingleAsync(s => s.Key == "netpress.general", cancellationToken);
                var s2 = await db2.Settings.SingleAsync(s => s.Key == "netpress.general", cancellationToken);

                s1.Value = """{"title":"first"}""";
                await db1.SaveChangesAsync(cancellationToken);
                s2.Value = """{"title":"second"}""";

                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db2.SaveChangesAsync(cancellationToken));
                Assert.Equal(2, s1.Version);
            }
        }
    }

    private sealed class TermFieldIndexPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            shell.Taxonomies.Add("catalog", t => t
                .Label("目录维度")
                .Public("catalog")
                .For("post")
                .Fields(f => f
                    .Decimal("weight", "权重", indexed: true)
                    .Text("region", "地区", indexed: true)
                    .Boolean("featured", "精选", indexed: true)
                    .DateTime("launched_at", "上线时间", indexed: true)
                    .Select("tags", "标记", ["a", "b", "c"], indexed: true, multiple: true)
                    .Media("cover", "封面", indexed: true)
                    .Text("note", "备注", indexed: false)));
            shell.Taxonomies.Add("batch-big", t => t.Label("大组").Public("batch-big").For("post"));
            shell.Taxonomies.Add("batch-small-a", t => t.Label("小组甲").Public("batch-small-a").For("post"));
            shell.Taxonomies.Add("batch-small-b", t => t.Label("小组乙").Public("batch-small-b").For("post"));
            shell.Taxonomies.Add("batch-empty", t => t.Label("空组").Public("batch-empty").For("post"));
            shell.Hooks.On(TermHooks.Saving.For("catalog"), static async (args, context) =>
            {
                if (args.Draft.Name == "trigger-savepoint-fail" && args.Draft.Description is { } rawTargetId
                    && long.TryParse(rawTargetId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var targetId)
                    && args.Draft.Slug is { Length: > 0 } collidingSlug)
                {
                    // 在保存点建立前抢占同名 slug，令 SaveAsync 在删除旧索引之后、单次 SaveChanges 时触发唯一键冲突。
                    var database = context.Services.GetRequiredService<NetPressDbContext>();
                    await database.Terms.Where(t => t.Id == targetId)
                        .ExecuteUpdateAsync(s => s.SetProperty(static t => t.Slug, collidingSlug), context.CancellationToken);
                }
            }, id: "catalog-savepoint-collision");
        }
    }

    private sealed class FailOnceReleaseSavepointInterceptor : DbTransactionInterceptor
    {
        private int _savepointDepth;

        public bool FailNextRelease { get; set; }

        public override ValueTask<InterceptionResult> CreatingSavepointAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (FailNextRelease)
            {
                _savepointDepth++;
            }

            return base.CreatingSavepointAsync(transaction, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult> ReleasingSavepointAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (FailNextRelease && _savepointDepth > 0 && --_savepointDepth == 0)
            {
                FailNextRelease = false;
                throw new InvalidOperationException("injected savepoint release failure");
            }

            return base.ReleasingSavepointAsync(transaction, eventData, result, cancellationToken);
        }
    }

    private static async Task 术语字段索引跨库筛选排序与回填(TestSite site, IDatabaseProvider provider, string connectionString, string slug, CancellationToken cancellationToken)
    {
        static IReadOnlyDictionary<string, JsonElement> JsonFields(params (string Key, string Json)[] pairs)
        {
            var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var (key, json) in pairs)
            {
                using var doc = JsonDocument.Parse(json);
                map[key] = doc.RootElement.Clone();
            }

            return map;
        }

        await using var scope = site.CreateScope();
        var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
        var indexer = scope.ServiceProvider.GetRequiredService<ITermIndexer>();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();

        var neg = (await terms.SaveAsync(new TermDraft("catalog")
        {
            Name = "负权",
            Slug = $"{slug}-neg",
            Fields = JsonFields(("weight", "-1.5"), ("region", "\"jp-west\""), ("featured", "true"), ("launched_at", "\"2026-10-01T00:00:00Z\""), ("tags", "[\"b\",\"a\"]"), ("cover", "101"), ("note", "\"n1\"")),
        }, cancellationToken)).Term!;
        var zero = (await terms.SaveAsync(new TermDraft("catalog")
        {
            Name = "零权",
            Slug = $"{slug}-zero",
            Fields = JsonFields(("weight", "0"), ("region", "\"jp\""), ("featured", "false"), ("launched_at", "\"2026-10-02T00:00:00Z\""), ("tags", "[\"b\",\"c\"]"), ("cover", "102")),
        }, cancellationToken)).Term!;
        var tie1 = (await terms.SaveAsync(new TermDraft("catalog")
        {
            Name = "同权一",
            Slug = $"{slug}-tie1",
            Fields = JsonFields(("weight", "10.25"), ("region", "\"cn\""), ("featured", "true"), ("launched_at", "\"2026-10-03T00:00:00Z\""), ("cover", "101")),
        }, cancellationToken)).Term!;
        var tie2 = (await terms.SaveAsync(new TermDraft("catalog")
        {
            Name = "同权二",
            Slug = $"{slug}-tie2",
            Fields = JsonFields(("weight", "10.25"), ("region", "\"kr\""), ("featured", "false"), ("launched_at", "\"2026-10-04T00:00:00Z\"")),
        }, cancellationToken)).Term!;
        var miss1 = (await terms.SaveAsync(new TermDraft("catalog") { Name = "缺省一", Slug = $"{slug}-miss1", Fields = JsonFields(("note", "\"only-note\"")) }, cancellationToken)).Term!;
        var miss2 = (await terms.SaveAsync(new TermDraft("catalog") { Name = "缺省二", Slug = $"{slug}-miss2" }, cancellationToken)).Term!;

        var baseQuery = TermQuery.For("catalog");
        // 跨三库契约：升降序均缺失值排末尾，0 视为有效值，同值按术语 ID 升序
        Assert.Equal(new[] { neg.Id, zero.Id, tie1.Id, tie2.Id, miss1.Id, miss2.Id },
            (await terms.QueryAsync(baseQuery.OrderByFieldValue("weight"), cancellationToken)).Items.Select(static t => t.Id));
        Assert.Equal(new[] { tie1.Id, tie2.Id, zero.Id, neg.Id, miss1.Id, miss2.Id },
            (await terms.QueryAsync(baseQuery.OrderByFieldValue("weight", descending: true), cancellationToken)).Items.Select(static t => t.Id));
        // 分页跨页稳定且 Total 精确
        var page1 = await terms.QueryAsync(baseQuery.OrderByFieldValue("weight", descending: true).Paged(1, 2), cancellationToken);
        var page2 = await terms.QueryAsync(baseQuery.OrderByFieldValue("weight", descending: true).Paged(2, 2), cancellationToken);
        var page3 = await terms.QueryAsync(baseQuery.OrderByFieldValue("weight", descending: true).Paged(3, 2), cancellationToken);
        Assert.Equal(6, page1.Total);
        Assert.Equal(6, page2.Total);
        Assert.Equal(6, page3.Total);
        Assert.Equal(new[] { tie1.Id, tie2.Id }, page1.Items.Select(static t => t.Id));
        Assert.Equal(new[] { zero.Id, neg.Id }, page2.Items.Select(static t => t.Id));
        Assert.Equal(new[] { miss1.Id, miss2.Id }, page3.Items.Select(static t => t.Id));

        // 多值字段按 MIN 排序（缺失在后），筛选不产生重复行
        Assert.Equal(new[] { neg.Id, zero.Id, tie1.Id, tie2.Id, miss1.Id, miss2.Id },
            (await terms.QueryAsync(baseQuery.OrderByFieldValue("tags"), cancellationToken)).Items.Select(static t => t.Id));
        Assert.Equal(new[] { zero.Id, neg.Id, tie1.Id, tie2.Id, miss1.Id, miss2.Id },
            (await terms.QueryAsync(baseQuery.OrderByFieldValue("tags", descending: true), cancellationToken)).Items.Select(static t => t.Id));
        var multi = await terms.QueryAsync(baseQuery.WhereField("tags", FieldOp.Equal, "b").OrderByFieldValue("weight"), cancellationToken);
        Assert.Equal(2, multi.Total);
        Assert.Equal(new[] { neg.Id, zero.Id }, multi.Items.Select(static t => t.Id));
        Assert.Equal(new[] { tie1.Id, tie2.Id, miss1.Id, miss2.Id },
            (await terms.QueryAsync(baseQuery.WhereField("tags", FieldOp.NotEqual, "b").OrderByFieldValue("weight"), cancellationToken)).Items.Select(static t => t.Id));

        // 文本、布尔、时间、引用过滤组合
        Assert.Equal(new[] { neg.Id, zero.Id },
            (await terms.QueryAsync(baseQuery.WhereField("region", FieldOp.StartsWith, "jp").OrderByFieldValue("launched_at"), cancellationToken)).Items.Select(static t => t.Id));
        Assert.Equal(new[] { neg.Id, tie1.Id },
            (await terms.QueryAsync(baseQuery.WhereField("featured", FieldOp.Equal, true).WhereField("cover", FieldOp.Equal, 101).OrderByFieldValue("weight"), cancellationToken)).Items.Select(static t => t.Id));
        Assert.Equal(new[] { tie1.Id, tie2.Id },
            (await terms.QueryAsync(baseQuery.WhereField("launched_at", FieldOp.GreaterOrEqual, new DateTimeOffset(2026, 10, 3, 0, 0, 0, TimeSpan.Zero)).OrderByFieldValue("launched_at"), cancellationToken)).Items.Select(static t => t.Id));

        // 回填（不附带提交调用方上下文上的无关挂起改动）、乐观并发冲突不破坏索引、级联删除清理索引
        var beforeReindex = await db.TermFieldIndex.AsNoTracking().CountAsync(i => i.Taxonomy == "catalog", cancellationToken);
        Assert.True(beforeReindex > 0);
        Assert.Equal(beforeReindex, await db.TermFieldIndex.Where(i => i.Taxonomy == "catalog").ExecuteDeleteAsync(cancellationToken));
        Assert.Equal(0, (await terms.QueryAsync(baseQuery.WhereField("featured", FieldOp.Equal, true), cancellationToken)).Total);
        var pendingReindexSettingKey = $"reindex-uncommitted-{slug}";
        var pendingReindexSetting = new SettingRecord { Key = pendingReindexSettingKey, Value = """{"pending":true}""" };
        db.Settings.Add(pendingReindexSetting);
        Assert.Equal(6, await indexer.ReindexAsync("catalog", cancellationToken));
        Assert.Equal(EntityState.Added, db.Entry(pendingReindexSetting).State);
        await using (var reindexVerifyScope = site.CreateScope())
        {
            var reindexVerifyDb = reindexVerifyScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.False(await reindexVerifyDb.Settings.AsNoTracking().AnyAsync(s => s.Key == pendingReindexSettingKey, cancellationToken));
        }
        db.Entry(pendingReindexSetting).State = EntityState.Detached;
        Assert.Equal(beforeReindex, await db.TermFieldIndex.AsNoTracking().CountAsync(i => i.Taxonomy == "catalog", cancellationToken));
        // 回填后全部四类索引列（文本/多值文本、数值、时间、引用）跨三库完整核对
        Assert.Equal(2, (await terms.QueryAsync(baseQuery.WhereField("featured", FieldOp.Equal, true), cancellationToken)).Total);
        Assert.Equal(new[] { tie1.Id, tie2.Id },
            (await terms.QueryAsync(baseQuery.WhereField("launched_at", FieldOp.GreaterOrEqual, new DateTimeOffset(2026, 10, 3, 0, 0, 0, TimeSpan.Zero)).OrderByFieldValue("launched_at"), cancellationToken)).Items.Select(static t => t.Id));
        Assert.Equal(new[] { neg.Id, zero.Id, tie1.Id, tie2.Id, miss1.Id, miss2.Id },
            (await terms.QueryAsync(baseQuery.OrderByFieldValue("weight"), cancellationToken)).Items.Select(static t => t.Id));
        Assert.Equal(new[] { neg.Id, zero.Id },
            (await terms.QueryAsync(baseQuery.WhereField("region", FieldOp.StartsWith, "jp").OrderByFieldValue("launched_at"), cancellationToken)).Items.Select(static t => t.Id));
        Assert.Equal(new[] { neg.Id, zero.Id },
            (await terms.QueryAsync(baseQuery.WhereField("tags", FieldOp.Equal, "b").OrderByFieldValue("weight"), cancellationToken)).Items.Select(static t => t.Id));
        Assert.Equal(new[] { neg.Id, zero.Id, tie1.Id, tie2.Id, miss1.Id, miss2.Id },
            (await terms.QueryAsync(baseQuery.OrderByFieldValue("tags"), cancellationToken)).Items.Select(static t => t.Id));
        Assert.Equal(new[] { neg.Id, tie1.Id },
            (await terms.QueryAsync(baseQuery.WhereField("featured", FieldOp.Equal, true).WhereField("cover", FieldOp.Equal, 101).OrderByFieldValue("weight"), cancellationToken)).Items.Select(static t => t.Id));

        var updatedNeg = (await terms.SaveAsync(neg.ToDraft() with { Fields = JsonFields(("weight", "99")) }, cancellationToken)).Term!;
        await Assert.ThrowsAsync<ContentConflictException>(() => terms.SaveAsync(neg.ToDraft() with { Fields = JsonFields(("weight", "-50")) }, cancellationToken));
        Assert.Equal(new[] { updatedNeg.Id },
            (await terms.QueryAsync(baseQuery.WhereField("weight", FieldOp.Equal, 99), cancellationToken)).Items.Select(static t => t.Id));

        // 复用外层事务时：旧索引删除后写库失败，保存点回滚必须恢复旧索引、不写半套数据，
        // 且不丢失外层调用方在同一 DbContext 上对其他实体及同一目标术语尚未提交的改动
        var callerKey = $"caller-savepoint-{slug}";
        db.Settings.Add(new SettingRecord { Key = callerKey, Value = """{"state":"before"}""" });
        await db.SaveChangesAsync(cancellationToken);

        int initialCallerVersion;
        int initialTermVersion;
        await using (var ambient = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var callerSetting = await db.Settings.SingleAsync(s => s.Key == callerKey, cancellationToken);
            initialCallerVersion = callerSetting.Version;
            callerSetting.Value = """{"state":"after-caller-edit"}""";
            var trackedNeg = await db.Terms.SingleAsync(t => t.Id == updatedNeg.Id, cancellationToken);
            initialTermVersion = trackedNeg.Version;
            trackedNeg.Count = 42;
            await Assert.ThrowsAsync<ContentException>(() => terms.SaveAsync(updatedNeg.ToDraft() with
            {
                Name = "trigger-savepoint-fail",
                Slug = $"{slug}-collide",
                Description = zero.Id.ToString(CultureInfo.InvariantCulture),
                Fields = JsonFields(("weight", "777")),
            }, cancellationToken));
            Assert.Equal(EntityState.Modified, db.Entry(callerSetting).State);
            Assert.Equal(initialCallerVersion, callerSetting.Version);
            Assert.Equal(EntityState.Modified, db.Entry(trackedNeg).State);
            Assert.Equal(42, trackedNeg.Count);
            Assert.Equal("负权", trackedNeg.Name);
            Assert.Equal($"{slug}-neg", trackedNeg.Slug);
            Assert.Equal(initialTermVersion, trackedNeg.Version);
            await db.SaveChangesAsync(cancellationToken);
            await ambient.CommitAsync(cancellationToken);
        }

        await using (var verifyScope = site.CreateScope())
        {
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var verifyTerms = verifyScope.ServiceProvider.GetRequiredService<ITermStore>();
            var reloadedNeg = await verifyTerms.GetAsync(updatedNeg.Id, cancellationToken);
            Assert.NotNull(reloadedNeg);
            Assert.Equal("负权", reloadedNeg!.Name);
            Assert.Equal($"{slug}-neg", reloadedNeg.Slug);
            Assert.Equal(42, reloadedNeg.Count);
            Assert.Equal(initialTermVersion + 1, reloadedNeg.Version);
            Assert.Equal(99, reloadedNeg.Fields["weight"].GetDecimal());
            Assert.Equal(new[] { updatedNeg.Id },
                (await verifyTerms.QueryAsync(baseQuery.WhereField("weight", FieldOp.Equal, 99), cancellationToken)).Items.Select(static t => t.Id));
            Assert.Empty((await verifyTerms.QueryAsync(baseQuery.WhereField("weight", FieldOp.Equal, 777), cancellationToken)).Items);
            var reloadedSetting = await verifyDb.Settings.AsNoTracking().SingleAsync(s => s.Key == callerKey, cancellationToken);
            Assert.Equal(initialCallerVersion + 1, reloadedSetting.Version);
            using var settingDoc = JsonDocument.Parse(reloadedSetting.Value);
            Assert.Equal("after-caller-edit", settingDoc.RootElement.GetProperty("state").GetString());
        }

        // SaveChangesDeferredAsync 成功、随后 ReleaseSavepointAsync 失败：
        // 外层调用方此前已做过一次 SaveChangesAsync(false)（处于 Version = V+1、OriginalValue = V、IsModified = true），
        // 保存点回滚后必须精准恢复为保存前版本三元组，调用方继续 SaveChangesAsync + CommitAsync 不得误报并发冲突。
        var releaseInterceptor = new FailOnceReleaseSavepointInterceptor();
        var releaseOptions = new DbContextOptionsBuilder<NetPressDbContext>();
        provider.Configure(releaseOptions, connectionString);
        releaseOptions.AddInterceptors(releaseInterceptor);
        await using (var releaseScope = site.CreateScope())
        await using (var releaseDb = new NetPressDbContext(releaseOptions.Options, site.HostServices.GetRequiredService<TimeProvider>()))
        {
            var releaseTerms = new TermStore(
                releaseDb,
                releaseScope.ServiceProvider.GetRequiredService<ITaxonomyRegistry>(),
                releaseScope.ServiceProvider.GetRequiredService<FieldValidator>(),
                releaseScope.ServiceProvider.GetRequiredService<ISlugGenerator>(),
                releaseScope.ServiceProvider.GetRequiredService<IHooks>(),
                releaseScope.ServiceProvider.GetRequiredService<IObjectCache>(),
                NullLogger<TermStore>.Instance,
                releaseScope.ServiceProvider.GetService<ISettingStore>());

            int preTermVersion;
            int preSettingVersion;
            await using (var ambient = await releaseDb.Database.BeginTransactionAsync(cancellationToken))
            {
                var trackedNeg = await releaseDb.Terms.SingleAsync(t => t.Id == updatedNeg.Id, cancellationToken);
                var callerSetting = await releaseDb.Settings.SingleAsync(s => s.Key == callerKey, cancellationToken);
                preTermVersion = trackedNeg.Version;
                preSettingVersion = callerSetting.Version;

                trackedNeg.Count = 99;
                callerSetting.Value = """{"state":"before-release-fail"}""";
                await releaseDb.SaveChangesAsync(acceptAllChangesOnSuccess: false, cancellationToken);
                Assert.Equal(preTermVersion + 1, trackedNeg.Version);
                Assert.Equal(preTermVersion, releaseDb.Entry(trackedNeg).Property(nameof(TermRecord.Version)).OriginalValue);
                Assert.True(releaseDb.Entry(trackedNeg).Property(nameof(TermRecord.Version)).IsModified);
                Assert.Equal(preSettingVersion + 1, callerSetting.Version);
                Assert.Equal(preSettingVersion, releaseDb.Entry(callerSetting).Property(nameof(SettingRecord.Version)).OriginalValue);
                Assert.True(releaseDb.Entry(callerSetting).Property(nameof(SettingRecord.Version)).IsModified);

                var currentNeg = await releaseTerms.GetAsync(updatedNeg.Id, cancellationToken);
                Assert.NotNull(currentNeg);
                Assert.Equal(preTermVersion + 1, currentNeg!.Version);

                releaseInterceptor.FailNextRelease = true;
                await Assert.ThrowsAsync<InvalidOperationException>(() => releaseTerms.SaveAsync(currentNeg.ToDraft() with
                {
                    Name = "should-rollback-on-release",
                    Fields = JsonFields(("weight", "888")),
                }, cancellationToken));

                Assert.Equal(EntityState.Modified, releaseDb.Entry(trackedNeg).State);
                Assert.Equal(99, trackedNeg.Count);
                Assert.Equal("负权", trackedNeg.Name);
                Assert.Equal(preTermVersion + 1, trackedNeg.Version);
                Assert.Equal(preTermVersion, releaseDb.Entry(trackedNeg).Property(nameof(TermRecord.Version)).OriginalValue);
                Assert.True(releaseDb.Entry(trackedNeg).Property(nameof(TermRecord.Version)).IsModified);

                Assert.Equal(EntityState.Modified, releaseDb.Entry(callerSetting).State);
                Assert.Equal(preSettingVersion + 1, callerSetting.Version);
                Assert.Equal(preSettingVersion, releaseDb.Entry(callerSetting).Property(nameof(SettingRecord.Version)).OriginalValue);
                Assert.True(releaseDb.Entry(callerSetting).Property(nameof(SettingRecord.Version)).IsModified);

                callerSetting.Value = """{"state":"after-release-retry"}""";
                await releaseDb.SaveChangesAsync(cancellationToken);
                await ambient.CommitAsync(cancellationToken);
            }

            await using var verifyReleaseScope = site.CreateScope();
            var verifyReleaseDb = verifyReleaseScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var verifyReleaseTerms = verifyReleaseScope.ServiceProvider.GetRequiredService<ITermStore>();
            var reloadedAfterRelease = await verifyReleaseTerms.GetAsync(updatedNeg.Id, cancellationToken);
            Assert.NotNull(reloadedAfterRelease);
            Assert.Equal("负权", reloadedAfterRelease!.Name);
            Assert.Equal(99, reloadedAfterRelease.Count);
            Assert.Equal(preTermVersion + 2, reloadedAfterRelease.Version);
            Assert.Equal(99, reloadedAfterRelease.Fields["weight"].GetDecimal());
            Assert.Equal(new[] { updatedNeg.Id },
                (await verifyReleaseTerms.QueryAsync(baseQuery.WhereField("weight", FieldOp.Equal, 99), cancellationToken)).Items.Select(static t => t.Id));
            Assert.Empty((await verifyReleaseTerms.QueryAsync(baseQuery.WhereField("weight", FieldOp.Equal, 888), cancellationToken)).Items);
            var reloadedAfterSetting = await verifyReleaseDb.Settings.AsNoTracking().SingleAsync(s => s.Key == callerKey, cancellationToken);
            Assert.Equal(preSettingVersion + 2, reloadedAfterSetting.Version);
            using var afterReleaseDoc = JsonDocument.Parse(reloadedAfterSetting.Value);
            Assert.Equal("after-release-retry", afterReleaseDoc.RootElement.GetProperty("state").GetString());

            Assert.True(await verifyReleaseTerms.DeleteAsync(updatedNeg.Id, cancellationToken));
            Assert.Equal(0, await verifyReleaseDb.TermFieldIndex.AsNoTracking().CountAsync(i => i.TermId == updatedNeg.Id, cancellationToken));

            // 多分类法批量窗口查询跨三库对照验收：大组截断不饿死小组、空组保键、重复输入去重、同名按 ID 升序、恰满 K、hideEmpty 与单分类法快路径
            string[] batchTaxonomies = ["batch-big", "batch-small-a", "batch-small-b", "batch-empty"];
            var bigNames = new[] { "alpha", "bravo", "dup", "dup", "charlie", "delta", "echo", "foxtrot", "golf", "hotel", "india", "juliet" };
            for (var i = 0; i < bigNames.Length; i++)
            {
                var saved = await verifyReleaseTerms.SaveAsync(new TermDraft("batch-big")
                {
                    Name = bigNames[i],
                    Slug = $"{slug}-big-{i:D2}",
                }, cancellationToken);
                Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
                // 让靠前的 alpha/bravo 为空，测试 hideEmpty=true 时空项不挤占配额
                if (i >= 2 && i % 2 == 0)
                {
                    var termId = saved.Term!.Id;
                    await verifyReleaseDb.Terms.Where(t => t.Id == termId)
                        .ExecuteUpdateAsync(s => s.SetProperty(static t => t.Count, i + 1), cancellationToken);
                }
            }

            var smallANames = new[] { "same", "same", "beta" };
            for (var i = 0; i < smallANames.Length; i++)
            {
                var saved = await verifyReleaseTerms.SaveAsync(new TermDraft("batch-small-a")
                {
                    Name = smallANames[i],
                    Slug = $"{slug}-small-a-{i:D2}",
                }, cancellationToken);
                Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
                if (i > 0)
                {
                    var termId = saved.Term!.Id;
                    await verifyReleaseDb.Terms.Where(t => t.Id == termId)
                        .ExecuteUpdateAsync(s => s.SetProperty(static t => t.Count, i), cancellationToken);
                }
            }

            for (var i = 0; i < 2; i++)
            {
                var saved = await verifyReleaseTerms.SaveAsync(new TermDraft("batch-small-b")
                {
                    Name = $"only-empty-{i}",
                    Slug = $"{slug}-small-b-{i:D2}",
                }, cancellationToken);
                Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            }

            async Task AssertMatchesSingleQueriesAsync(IReadOnlyList<string> input, int limit, bool hideEmpty)
            {
                var actual = await verifyReleaseTerms.ForTaxonomiesAsync(input, limit, hideEmpty, cancellationToken);
                var expectedKeys = input.Distinct(StringComparer.Ordinal).ToArray();
                Assert.Equal(expectedKeys.Length, actual.Count);
                foreach (var taxonomy in expectedKeys)
                {
                    Assert.True(actual.ContainsKey(taxonomy));
                    var expected = (await verifyReleaseTerms.QueryAsync(
                        new TermQuery { Taxonomy = taxonomy, PageSize = limit, HideEmpty = hideEmpty, Order = TermOrder.Name },
                        cancellationToken)).Items;
                    Assert.Equal(expected.Select(static t => t.Id), actual[taxonomy].Select(static t => t.Id));
                    Assert.Equal(expected.Select(static t => t.Slug), actual[taxonomy].Select(static t => t.Slug));
                    Assert.Equal(expected.Select(static t => t.Count), actual[taxonomy].Select(static t => t.Count));
                }
            }

            Assert.Empty(await verifyReleaseTerms.ForTaxonomiesAsync([], 5, hideEmpty: false, cancellationToken));
            // 超过 K（batch-big=12 > 5）、小于 K（small-a=3, small-b=2）、空组（batch-empty=0）、重复输入（batch-small-a 传两次）
            await AssertMatchesSingleQueriesAsync(["batch-big", "batch-small-a", "batch-small-b", "batch-empty", "batch-small-a"], limit: 5, hideEmpty: false);
            // 恰满 K（batch-big=12 == 12）
            await AssertMatchesSingleQueriesAsync(batchTaxonomies, limit: 12, hideEmpty: false);
            // hideEmpty=true：空项不占配额，全空分类法 batch-small-b 保留键并返空列表
            await AssertMatchesSingleQueriesAsync(batchTaxonomies, limit: 3, hideEmpty: true);
            // 单分类法快路径对照
            await AssertMatchesSingleQueriesAsync(["batch-big"], limit: 5, hideEmpty: false);
            await AssertMatchesSingleQueriesAsync(["batch-big"], limit: 3, hideEmpty: true);
            // 跨分块（> 50 个不同分类法）对照：第 1 块与第 2 块（第 51/52 项）均含真实数据，验证跨块合并与顺序一致
            var crossChunk = new List<string> { "batch-big", "batch-small-a" };
            crossChunk.AddRange(Enumerable.Range(1, 48).Select(static i => $"batch-pad-{i:D2}"));
            crossChunk.Add("batch-small-b");
            crossChunk.Add("batch-empty");
            var crossChunkResult = await verifyReleaseTerms.ForTaxonomiesAsync(crossChunk, limitPerTaxonomy: 5, hideEmpty: false, cancellationToken);
            Assert.Equal(52, crossChunkResult.Count);
            foreach (var taxonomy in batchTaxonomies)
            {
                var expected = (await verifyReleaseTerms.QueryAsync(
                    new TermQuery { Taxonomy = taxonomy, PageSize = 5, Order = TermOrder.Name },
                    cancellationToken)).Items;
                Assert.Equal(expected.Select(static t => t.Id), crossChunkResult[taxonomy].Select(static t => t.Id));
            }
            Assert.Empty(crossChunkResult["batch-pad-01"]);
            Assert.Empty(crossChunkResult["batch-pad-48"]);

            await verifyReleaseDb.Terms.Where(t => batchTaxonomies.Contains(t.Taxonomy)).ExecuteDeleteAsync(cancellationToken);
        }
    }

    private static async Task 动态可回收插件迁移与跨库唯一键及只读拒迁(
        IDatabaseProvider provider,
        string connectionString,
        CancellationToken cancellationToken)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var pluginId = $"acme.dynmig{suffix}";
        var tableName = $"acme_dynmig{suffix}_items";
        var historyTable = PluginDbContext.MigrationsHistoryTableOf(pluginId);
        var assemblyName = $"Acme.DynamicMigrate.{suffix}";
        var root = Path.Combine(Path.GetTempPath(), "netpress-tests", $"dynmig-{suffix}");
        var installRoot = Path.Combine(root, "plugins");
        var packageDir = Path.Combine(installRoot, pluginId, "1.0.0");
        var shadowDir = Path.Combine(root, "shadow");
        Directory.CreateDirectory(packageDir);

        try
        {
            var source = $$"""
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                using Microsoft.Extensions.DependencyInjection;
                using NetPress;
                using NetPress.Data;
                using NetPress.Plugins;

                [assembly: PluginEntry(typeof(Acme.DynamicMigrate.DynamicMigratePlugin))]

                namespace Acme.DynamicMigrate;

                public sealed class DynamicItem
                {
                    public long Id { get; set; }
                    public string? Code { get; set; }
                }

                public sealed class DynamicMigrateDbContext(DbContextOptions<DynamicMigrateDbContext> options)
                    : PluginDbContext(options)
                {
                    public DbSet<DynamicItem> Items => Set<DynamicItem>();

                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        base.OnModelCreating(modelBuilder);
                        var entity = modelBuilder.Entity<DynamicItem>();
                        entity.ToTable("items");
                        entity.HasKey(static x => x.Id);
                        entity.Property(static x => x.Code).HasMaxLength(64).IsRequired(false);
                        entity.HasIndex(static x => x.Code).IsUnique();
                        ApplyConventions(modelBuilder);
                    }
                }

                public sealed class DynamicReadOnlyDbContext(DbContextOptions<DynamicReadOnlyDbContext> options)
                    : PluginDbContext(options)
                {
                    public DbSet<DynamicItem> Items => Set<DynamicItem>();

                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        base.OnModelCreating(modelBuilder);
                        var entity = modelBuilder.Entity<DynamicItem>();
                        entity.ToTable("items");
                        entity.HasKey(static x => x.Id);
                        entity.Property(static x => x.Code).HasMaxLength(64).IsRequired(false);
                        ApplyConventions(modelBuilder);
                    }
                }

                [DbContext(typeof(DynamicMigrateDbContext))]
                [Migration("20261208000000_Initial")]
                public sealed class Initial : Migration
                {
                    private const string TableName = "{{tableName}}";

                    protected override void Up(MigrationBuilder migrationBuilder)
                    {
                        migrationBuilder.CreateTable(
                            name: TableName,
                            columns: table => new
                            {
                                id = table.Column<long>(nullable: false),
                                code = table.Column<string>(maxLength: 64, nullable: false),
                            },
                            constraints: table => table.PrimaryKey("pk_" + TableName, x => x.id));
                        migrationBuilder.AddIdentity(TableName, "id");
                        migrationBuilder.CreateIndex("ux_" + TableName + "_code", TableName, "code", unique: true);
                    }

                    protected override void Down(MigrationBuilder migrationBuilder)
                    {
                        migrationBuilder.DropTable(TableName);
                    }
                }

                public sealed class DynamicMigratePlugin : Plugin
                {
                    public override void ConfigureServices(IServiceCollection services, PluginContext context)
                    {
                        services.AddPluginDbContext<DynamicMigrateDbContext>(context);
                        services.AddPluginReadOnlyDbContext<DynamicReadOnlyDbContext>(context);
                    }
                }
                """;

            var referencePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var tpa = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? string.Empty)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            foreach (var path in tpa)
            {
                referencePaths[Path.GetFileName(path)] = path;
            }
            foreach (var asm in new[]
            {
                typeof(Plugin).Assembly,
                typeof(PluginDbContext).Assembly,
                typeof(DbContext).Assembly,
                typeof(Migration).Assembly,
                typeof(RelationalDatabaseFacadeExtensions).Assembly,
            })
            {
                referencePaths.TryAdd(Path.GetFileName(asm.Location), asm.Location);
            }
            var references = referencePaths.Values.Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToArray();

            var compilation = CSharpCompilation.Create(
                assemblyName,
                [CSharpSyntaxTree.ParseText(source, cancellationToken: cancellationToken)],
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            using (var buffer = new MemoryStream())
            {
                var emit = compilation.Emit(buffer, cancellationToken: cancellationToken);
                Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)));
                File.WriteAllBytes(Path.Combine(packageDir, assemblyName + ".dll"), buffer.ToArray());
            }

            File.WriteAllText(
                Path.Combine(packageDir, "plugin.json"),
                $$"""
                {
                  "id": "{{pluginId}}",
                  "name": "Dynamic Migrate Probe",
                  "version": "1.0.0",
                  "assembly": "{{assemblyName}}.dll"
                }
                """);

            await using var fixture = new ShellFixture();
            await using var site = await fixture.CreateSiteAsync(
                plugins: [typeof(PostsPlugin)],
                configure: kernel => kernel.ConfigurePlugins(options =>
                {
                    options.InstallDirectory = installRoot;
                    options.ShadowCopyDirectory = shadowDir;
                }),
                hostServices: services => services
                    .AddNetPressData(provider, connectionString)
                    .AddNetPressLocalization()
                    .AddNetPressContent()
                    .AddNetPressRouting()
                    .AddNetPressTheming()
                    .AddNetPressBlocks()
                    .AddNetPressIdentity()
                    .AddNetPressJobs()
                    .AddNetPressMail()
                    .AddNetPressMedia()
                    .AddNetPressApi(),
                cancellationToken: cancellationToken);

            await EnableExerciseAndDisableDynamicPluginAsync(site, pluginId, tableName, historyTable, cancellationToken);
            await Task.Yield();

            var loader = site.HostServices.GetRequiredService<PluginLoader>();
            var expectedContextName = $"plugin:{pluginId}@1.0.0";
            Assert.Contains(loader.Diagnostics().Unloaded, info => info.Name == expectedContextName);

            var alive = true;
            for (var round = 0; round < 10 && alive; round++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                alive = loader.Diagnostics().Unloaded.Any(info => info.Name == expectedContextName && info.IsAlive);
            }

            Assert.False(alive, "动态迁移插件的可回收加载上下文在 10 轮 GC 后仍未释放。");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                try
                {
                    Directory.Delete(root, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task EnableExerciseAndDisableDynamicPluginAsync(
        TestSite site,
        string pluginId,
        string tableName,
        string historyTable,
        CancellationToken cancellationToken)
    {
        await site.Catalog.RefreshAsync(cancellationToken);
        var descriptor = Assert.Single(site.Catalog.Find(pluginId), static d => d.Origin == PluginOrigin.Installed);

        var enabled = await site.ShellHost.ReloadAsync(
            site.Shell.Descriptor with
            {
                Version = site.Shell.Descriptor.Version + 1,
                Plugins = [.. site.Shell.Descriptor.Plugins, new PluginRef(pluginId, descriptor.Version)],
            },
            cancellationToken);
        Assert.True(enabled.Succeeded, enabled.Error?.Message);
        if (enabled.Retirement is not null)
        {
            await enabled.Retirement.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }

        await ExerciseDynamicPluginAsync(site, pluginId, tableName, historyTable, cancellationToken);

        var disabled = await site.ReloadAsync([typeof(PostsPlugin)], cancellationToken);
        Assert.True(disabled.Succeeded, disabled.Error?.Message);
        if (disabled.Retirement is not null)
        {
            await disabled.Retirement.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task ExerciseDynamicPluginAsync(
        TestSite site,
        string pluginId,
        string tableName,
        string historyTable,
        CancellationToken cancellationToken)
    {
        var loaded = Assert.Single(site.Shell.Plugins, p => p.Context.Id == pluginId);
        Assert.True(loaded.Loaded.IsCollectible);

        var pluginAssembly = loaded.Loaded.Assembly;
        var dbType = pluginAssembly.GetType("Acme.DynamicMigrate.DynamicMigrateDbContext", throwOnError: true)!;
        var readOnlyType = pluginAssembly.GetType("Acme.DynamicMigrate.DynamicReadOnlyDbContext", throwOnError: true)!;
        var itemType = pluginAssembly.GetType("Acme.DynamicMigrate.DynamicItem", throwOnError: true)!;
        var codeProperty = itemType.GetProperty("Code")!;

        await using var scope = site.CreateScope();
        var db = (PluginDbContext)scope.ServiceProvider.GetRequiredService(dbType);
        Assert.True(ReferenceEquals(pluginAssembly, db.GetService<IMigrationsAssembly>().Assembly));
        Assert.Contains("20261208000000_Initial", await db.Database.GetAppliedMigrationsAsync(cancellationToken));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(cancellationToken));

        var first = Activator.CreateInstance(itemType)!;
        codeProperty.SetValue(first, "alpha");
        db.Add(first);
        await db.SaveChangesAsync(cancellationToken);

#pragma warning disable EF1002 // 测试表名仅由受控 GUID 前缀构成。
        var codes = await db.Database.SqlQueryRaw<string>($"SELECT code AS Value FROM {tableName}").ToArrayAsync(cancellationToken);
        Assert.Equal(["alpha"], codes);

        var pluginDb = scope.ServiceProvider.GetRequiredService<IPluginDatabase>();
        Assert.Throws<ArgumentNullException>(() => pluginDb.IsUniqueViolation((DbUpdateException)null!));
        Assert.Throws<ArgumentNullException>(() => pluginDb.IsUniqueViolation((DbException)null!));

        var duplicate = Activator.CreateInstance(itemType)!;
        codeProperty.SetValue(duplicate, "alpha");
        db.Add(duplicate);
        var efDuplicate = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(cancellationToken));
        Assert.True(pluginDb.IsUniqueViolation(efDuplicate));
        db.ChangeTracker.Clear();

        var sqlDuplicate = await Assert.ThrowsAnyAsync<DbException>(() =>
            db.Database.ExecuteSqlRawAsync($"INSERT INTO {tableName} (code) VALUES ('alpha')", cancellationToken));
        Assert.True(pluginDb.IsUniqueViolation(sqlDuplicate));

        var nonUnique = Activator.CreateInstance(itemType)!;
        codeProperty.SetValue(nonUnique, null);
        db.Add(nonUnique);
        var efNonUnique = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(cancellationToken));
        Assert.False(pluginDb.IsUniqueViolation(efNonUnique));
        db.ChangeTracker.Clear();

        var sqlNonUnique = await Assert.ThrowsAnyAsync<DbException>(() =>
            db.Database.ExecuteSqlRawAsync($"INSERT INTO {tableName} (code) VALUES (NULL)", cancellationToken));
        Assert.False(pluginDb.IsUniqueViolation(sqlNonUnique));

        var readOnlyDb = (PluginDbContext)scope.ServiceProvider.GetRequiredService(readOnlyType);
        await Assert.ThrowsAsync<InvalidOperationException>(() => readOnlyDb.Database.MigrateAsync(cancellationToken));

        await db.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {tableName}", cancellationToken);
        await db.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {historyTable}", cancellationToken);
#pragma warning restore EF1002
    }
}
