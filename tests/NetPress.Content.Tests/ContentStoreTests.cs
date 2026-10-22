using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

public sealed class ContentStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 新建内容生成slug与标识并触发保存钩子()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();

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
    }

    [Fact]
    public async Task 发布时填发布时间并触发状态与发布钩子()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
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
    }

    [Fact]
    public async Task 同类型内slug唯一不同类型可以相同()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();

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
    }

    [Fact]
    public async Task 查询按类型状态搜索分页排序()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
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

        var second = await store.QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Published).Paged(2, 2), Ct);
        Assert.Equal(["文章 3", "文章 1"], second.Items.Select(static c => c.Title));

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
    }

    [Fact]
    public async Task 删除后触发钩子()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var content = (await store.SaveAsync(new ContentDraft("post") { Title = "删我" }, Ct)).Content!;

        Assert.True(await store.DeleteAsync(content.Id, Ct));
        Assert.False(await store.DeleteAsync(content.Id, Ct));
        Assert.Null(await store.GetAsync(content.Id, Ct));
        Assert.Contains($"deleted:{content.Id}", factory.Recorder.Events);
    }
}
