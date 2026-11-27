using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Menus;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>内容存储：新建 / 发布 / 删除与钩子（带记录器的站点）；查询与 slug 唯一规则（裸站点）；否决、规范化与并发冲突。</summary>
public sealed class ContentStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 长别名在内容术语菜单与用户中各自去重()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var terms = services.GetRequiredService<ITermStore>();
        var menus = services.GetRequiredService<IMenuStore>();
        var users = services.GetRequiredService<IUserDirectory>();

        var slug = new string('a', Slugs.MaxLength);
        var second = slug[..^2] + "-2";
        var third = slug[..^2] + "-3";
        var index = 0;
        foreach (var (requested, expected) in new[] { ("short", "short"), ("short", "short-2"), (second, second), (slug, slug), (slug, third) })
        {
            var name = $"item-{++index}";
            Assert.Equal(expected, (await contents.SaveAsync(new ContentDraft("post") { Title = name, Slug = requested }, Ct)).Content!.Slug);
            Assert.Equal(expected, (await terms.SaveAsync(new TermDraft("tag") { Name = name, Slug = requested }, Ct)).Term!.Slug);
            Assert.Equal(expected, (await menus.SaveAsync(new MenuDraft { Name = name, Slug = requested }, Ct)).Menu!.Slug);
            Assert.Equal(expected, (await users.SaveAsync(new UserDraft { UserName = name, Email = $"{name}@test.example", Slug = requested }, "secret-pass-1", Ct)).User!.Slug);
        }
    }

    [Fact]
    public async Task 新建发布删除与钩子()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();

        // —— 步骤：新建内容生成 slug 与标识并触发保存钩子 ——
        var result = await store.SaveAsync(new ContentDraft("post") { Title = "  Hello World!  ", Body = BlockTree.FromText("第一段\n第二段") }, Ct);

        Assert.False(result.Vetoed);
        var content = result.Content!;
        Assert.True(content.Id > 0);
        Assert.NotEqual(Guid.Empty, content.Uid);
        Assert.Equal("hello-world", content.Slug);
        Assert.Equal("Hello World!", content.Title);
        Assert.Equal(ContentStatus.Draft, content.Status);
        Assert.Null(content.PublishedAt);
        Assert.Equal("zh-CN", content.Locale);
        Assert.Equal(0, content.Version);
        Assert.Equal(2, content.Body.Blocks.Count);
        Assert.Equal(["saved:post/hello-world:new", "status:->draft"], factory.Recorder.Events);

        var loaded = await store.GetAsync(content.Id, Ct);
        Assert.Equal(content, loaded);
        Assert.Equal(content, await store.FindAsync("post", "hello-world", Ct));
        Assert.Null(await store.FindAsync("page", "hello-world", Ct));

        // —— 步骤：发布时填发布时间并触发状态与发布钩子 ——
        var draft = (await store.SaveAsync(new ContentDraft("post") { Title = "草稿" }, Ct)).Content!;
        factory.Recorder.Clear();

        var published = (await store.SaveAsync(draft.ToDraft() with { Status = ContentStatus.Published }, Ct)).Content!;

        Assert.Equal(factory.Fixture.Clock.GetUtcNow(), published.PublishedAt);
        Assert.Equal(1, published.Version);
        Assert.Equal(["saved:post/草稿:update", "status:draft>published", "published:草稿"], factory.Recorder.Events);

        // 再保存一次不改状态：不再触发状态与发布钩子，发布时间保留
        factory.Recorder.Clear();
        var again = (await store.SaveAsync(published.ToDraft() with { Title = "改标题" }, Ct)).Content!;
        Assert.Equal(published.PublishedAt, again.PublishedAt);
        Assert.Equal("草稿", again.Slug);
        Assert.Equal(["saved:post/草稿:update"], factory.Recorder.Events);

        // —— 步骤：删除后触发钩子 ——
        var doomed = (await store.SaveAsync(new ContentDraft("post") { Title = "删我" }, Ct)).Content!;

        Assert.True(await store.DeleteAsync(doomed.Id, Ct));
        Assert.False(await store.DeleteAsync(doomed.Id, Ct));
        Assert.Null(await store.GetAsync(doomed.Id, Ct));
        Assert.Contains($"deleted:{doomed.Id}", factory.Recorder.Events);
    }

    [Fact]
    public async Task 查询按类型状态搜索分页排序且slug同类型内唯一()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();

        // —— 步骤：查询按类型、状态、搜索、分页、排序 ——
        for (var i = 1; i <= 7; i++)
        {
            factory.Fixture.Clock.Advance(TimeSpan.FromMinutes(1));
            _ = await store.SaveAsync(new ContentDraft("post") { Title = $"文章 {i}", Status = i % 2 == 0 ? ContentStatus.Draft : ContentStatus.Published, Excerpt = i == 3 ? "包含 钩子 一词" : null }, Ct);
        }

        _ = await store.SaveAsync(new ContentDraft("page") { Title = "关于", Status = ContentStatus.Published }, Ct);

        var published = await store.QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Published).Paged(1, 2), Ct);
        Assert.Equal(4, published.Total);
        Assert.Equal(2, published.TotalPages);
        Assert.Equal(["文章 7", "文章 5"], published.Items.Select(static c => c.Title));

        var secondPage = await store.QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Published).Paged(2, 2), Ct);
        Assert.Equal(["文章 3", "文章 1"], secondPage.Items.Select(static c => c.Title));

        var all = await store.QueryAsync(new ContentQuery { PageSize = 50, Order = ContentOrder.TitleAscending }, Ct);
        Assert.Equal(8, all.Total);
        Assert.Equal("关于", all.Items[0].Title);

        var search = await store.QueryAsync(new ContentQuery { Search = "钩子" }, Ct);
        Assert.Equal(["文章 3"], search.Items.Select(static c => c.Title));
        var likeEscaped = await store.QueryAsync(new ContentQuery { Search = "%" }, Ct);
        Assert.Equal(0, likeEscaped.Total);

        var empty = await store.QueryAsync(ContentQuery.For("post").Paged(9), Ct);
        Assert.Empty(empty.Items);
        Assert.Equal(7, empty.Total);

        // —— 步骤：同类型内 slug 唯一，不同类型可以相同 ——
        var first = (await store.SaveAsync(new ContentDraft("post") { Title = "About" }, Ct)).Content!;
        var second = (await store.SaveAsync(new ContentDraft("post") { Title = "About" }, Ct)).Content!;
        var third = (await store.SaveAsync(new ContentDraft("post") { Title = "about!" }, Ct)).Content!;
        var page = (await store.SaveAsync(new ContentDraft("page") { Title = "About" }, Ct)).Content!;
        var untitled = (await store.SaveAsync(new ContentDraft("post") { Title = "！！！" }, Ct)).Content!;

        Assert.Equal("about", first.Slug);
        Assert.Equal("about-2", second.Slug);
        Assert.Equal("about-3", third.Slug);
        Assert.Equal("about", page.Slug);
        Assert.Equal("untitled", untitled.Slug);

        // 改自己的标题不会把自己算成冲突
        var renamed = (await store.SaveAsync(first.ToDraft() with { Title = "About us" }, Ct)).Content!;
        Assert.Equal("about", renamed.Slug);
        var explicitSlug = (await store.SaveAsync(renamed.ToDraft() with { Slug = "about-2" }, Ct)).Content!;
        Assert.Equal("about-2-2", explicitSlug.Slug);

        // —— 步骤：相同发布时间按 ID 定位邻居，游标严格排除定位点，跨日仍按时间排序 ——
        var date = factory.Fixture.Clock.GetUtcNow().AddDays(-2);
        async Task<Content> PublishAsync(string title, DateTimeOffset publishedAt) =>
            (await store.SaveAsync(new ContentDraft("post") { Title = title, Status = ContentStatus.Published, PublishedAt = publishedAt }, Ct)).Content!;

        // 故意让最晚内容先取得 ID，证明跨日期时优先比较时间。
        var latest = await PublishAsync("游标最晚", date.AddDays(1));
        var earliest = await PublishAsync("游标最早", date.AddDays(-1));
        var sameBefore = await PublishAsync("同刻上一篇", date);
        var anchor = await PublishAsync("同刻定位点", date);
        var sameAfter = await PublishAsync("同刻下一篇", date);
        var cursorQuery = ContentQuery.For("post").WithStatus(ContentStatus.Published) with
        {
            Ids = [latest.Id, earliest.Id, sameBefore.Id, anchor.Id, sameAfter.Id],
            PageSize = 50,
        };
        var outlines = Assert.IsAssignableFrom<IContentOutlineStore>(store);
        async Task CheckAsync(ContentQuery query, params long[] expected)
        {
            var full = await store.QueryAsync(query, Ct);
            var outline = await outlines.QueryOutlineAsync(query, Ct);
            Assert.Equal(expected.Length, full.Total);
            Assert.Equal(expected, full.Items.Select(static item => item.Id));
            Assert.Equal(expected.Length, outline.Total);
            Assert.Equal(expected, outline.Items.Select(static item => item.Id));
            Assert.Same(full, await store.QueryAsync(query, Ct));
            Assert.Same(outline, await outlines.QueryOutlineAsync(query, Ct));
        }

        var beforeAnchor = cursorQuery with { PublishedBeforeCursor = new ContentCursor(date, anchor.Id) };
        var afterAnchor = cursorQuery with { PublishedAfterCursor = new ContentCursor(date, anchor.Id), Order = ContentOrder.PublishedAscending };
        await CheckAsync(beforeAnchor, sameBefore.Id, earliest.Id);
        await CheckAsync(afterAnchor, sameAfter.Id, latest.Id);
        // 分别只改变游标的 ID 或日期，连续查询及回读不能命中另一个定位点的缓存。
        await CheckAsync(beforeAnchor with { PublishedBeforeCursor = new ContentCursor(date, sameAfter.Id) }, anchor.Id, sameBefore.Id, earliest.Id);
        await CheckAsync(beforeAnchor with { PublishedBeforeCursor = new ContentCursor(date.AddDays(1), anchor.Id) }, latest.Id, sameAfter.Id, anchor.Id, sameBefore.Id, earliest.Id);
        await CheckAsync(afterAnchor with { PublishedAfterCursor = new ContentCursor(date, sameBefore.Id) }, anchor.Id, sameAfter.Id, latest.Id);
        await CheckAsync(afterAnchor with { PublishedAfterCursor = new ContentCursor(date.AddDays(-1), anchor.Id) }, sameBefore.Id, anchor.Id, sameAfter.Id, latest.Id);
        await CheckAsync(beforeAnchor, sameBefore.Id, earliest.Id);
        await CheckAsync(afterAnchor, sameAfter.Id, latest.Id);
        await CheckAsync(beforeAnchor with { Order = ContentOrder.PublishedAscending }, earliest.Id, sameBefore.Id);
        await CheckAsync(afterAnchor with { Order = ContentOrder.PublishedDescending }, latest.Id, sameAfter.Id);
        await CheckAsync(cursorQuery with { PublishedBeforeCursor = new ContentCursor(date.AddDays(-1), earliest.Id) });
        await CheckAsync(cursorQuery with { PublishedAfterCursor = new ContentCursor(date.AddDays(1), latest.Id) });
        await CheckAsync(cursorQuery with
        {
            PublishedAfterCursor = new ContentCursor(date.AddDays(-1), earliest.Id),
            PublishedBeforeCursor = new ContentCursor(date.AddDays(1), latest.Id),
            Order = ContentOrder.PublishedAscending,
        }, sameBefore.Id, anchor.Id, sameAfter.Id);
        // 原有截止日期仍包含等值发布时间，不因新增严格游标而改变调度语义。
        await CheckAsync(cursorQuery with { PublishedBefore = date }, sameAfter.Id, anchor.Id, sameBefore.Id, earliest.Id);

        // —— 步骤：只限制私密作者，其他作者的公开和草稿内容仍保留；未发布时间回退创建时间 ——
        var users = await TestUsers.CreateAsync(site, Ct);
        var ownId = users.Author.GetUserId()!.Value;
        var otherId = users.Editor.GetUserId()!.Value;
        async Task<Content> SaveForAsync(string title, string status, long authorId) =>
            (await store.SaveAsync(new ContentDraft("post") { Title = title, Status = status, AuthorId = authorId }, Ct)).Content!;
        var publicOther = await SaveForAsync("他人公开", ContentStatus.Published, otherId);
        var privateOwn = await SaveForAsync("本人私密", ContentStatus.Private, ownId);
        var privateOther = await SaveForAsync("他人私密", ContentStatus.Private, otherId);
        var draftOther = await SaveForAsync("他人草稿", ContentStatus.Draft, otherId);
        Assert.Null(privateOwn.PublishedAt);
        Assert.Null(draftOther.PublishedAt);
        var authorQuery = ContentQuery.For("post").WithStatus(ContentStatus.Published, ContentStatus.Private, ContentStatus.Draft) with
        {
            Ids = [publicOther.Id, privateOwn.Id, privateOther.Id, draftOther.Id],
            Order = ContentOrder.PublishedAscending,
            PrivateAuthorId = ownId,
        };
        await CheckAsync(authorQuery, publicOther.Id, privateOwn.Id, draftOther.Id);
        await CheckAsync(authorQuery with { PrivateAuthorId = otherId }, publicOther.Id, privateOther.Id, draftOther.Id);
        await CheckAsync(authorQuery with { PrivateAuthorId = null }, publicOther.Id, privateOwn.Id, privateOther.Id, draftOther.Id);
        await CheckAsync(authorQuery, publicOther.Id, privateOwn.Id, draftOther.Id);
        await CheckAsync(authorQuery with { PublishedBeforeCursor = new ContentCursor(privateOwn.CreatedAt, privateOwn.Id) }, publicOther.Id);
        await CheckAsync(authorQuery with { PublishedAfterCursor = new ContentCursor(privateOwn.CreatedAt, privateOwn.Id) }, draftOther.Id);
    }

    [Fact]
    public async Task 否决规范化与并发冲突()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(VetoPlugin), typeof(NormalizePlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();

        var vetoed = await store.SaveAsync(new ContentDraft("post") { Title = "禁词" }, Ct);
        Assert.True(vetoed.Vetoed);
        Assert.Equal(["标题含敏感词"], vetoed.Messages);
        Assert.Empty(factory.Recorder.Events);
        Assert.Equal(0, (await store.QueryAsync(new ContentQuery(), Ct)).Total);

        var normalized = (await store.SaveAsync(new ContentDraft("post") { Title = "Normal" }, Ct)).Content!;
        Assert.Equal("n-normal", normalized.Slug);
        var pageNotNormalized = (await store.SaveAsync(new ContentDraft("page") { Title = "Normal" }, Ct)).Content!;
        Assert.Equal("normal", pageNotNormalized.Slug);

        var stale = normalized.ToDraft() with { Title = "过时" };
        _ = await store.SaveAsync(normalized.ToDraft() with { Title = "先改" }, Ct);
        await Assert.ThrowsAsync<ContentConflictException>(() => store.SaveAsync(stale, Ct));
        await Assert.ThrowsAsync<ContentNotFoundException>(() => store.SaveAsync(stale with { Id = 9999 }, Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.SaveAsync(new ContentDraft("missing") { Title = "x" }, Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.SaveAsync(new ContentDraft("post") { Title = "x", Status = "weird" }, Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.SaveAsync(new ContentDraft("post") { Title = "x", Slug = "a b" }, Ct));

        var missingScheduleTime = await store.SaveAsync(new ContentDraft("post") { Title = "无时间定时", Status = ContentStatus.Scheduled }, Ct);
        Assert.True(missingScheduleTime.Vetoed);
        Assert.Contains("定时发布必须指定发布时间", missingScheduleTime.Messages);
    }
}
