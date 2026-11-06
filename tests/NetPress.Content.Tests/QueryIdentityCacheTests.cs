using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents.Taxonomies;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Contents.Tests;

public sealed class QueryIdentityCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 同一用户不同令牌范围分别缓存_相同身份复用结果()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ScopedQueryPlugin)], cancellationToken: Ct);
        _ = await site.Content.SaveAsync(new ContentDraft("post") { Title = "公开", Status = ContentStatus.Published }, Ct);
        _ = await site.Content.SaveAsync(new ContentDraft("post") { Title = "受限", Status = ContentStatus.Published }, Ct);
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        var query = ContentQuery.For("post").WithStatus(ContentStatus.Published);
        async Task<(ContentPage Full, ContentOutlinePage Outline)> ReadAsync(string scopes, bool noCache = false)
        {
            accessor.HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(NetPressClaims.UserId, "7"), new Claim(NetPressClaims.TokenScopes, scopes)], "token")),
            };
            await using var scope = site.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var intent = query with { NoCache = noCache };
            return (await store.QueryAsync(intent, Ct), await Assert.IsAssignableFrom<IContentOutlineStore>(store).QueryOutlineAsync(intent, Ct));
        }

        try
        {
            var full = await ReadAsync("read:restricted");
            Assert.Equal(2, full.Full.Total);
            Assert.Equal(2, full.Outline.Total);
            var hit = await ReadAsync("read:restricted");
            Assert.Same(full.Full, hit.Full);
            Assert.Same(full.Outline, hit.Outline);
            var limited = await ReadAsync("read:public");
            Assert.Equal(["公开"], limited.Full.Items.Select(static c => c.Title));
            Assert.Equal(["公开"], limited.Outline.Items.Select(static c => c.Title));
            hit = await ReadAsync("read:public");
            Assert.Same(limited.Full, hit.Full);
            Assert.Same(limited.Outline, hit.Outline);
            var uncached = await ReadAsync("read:restricted", noCache: true);
            var uncachedAgain = await ReadAsync("read:restricted", noCache: true);
            Assert.NotSame(full.Full, uncached.Full);
            Assert.NotSame(full.Outline, uncached.Outline);
            Assert.NotSame(uncached.Full, uncachedAgain.Full);
            Assert.NotSame(uncached.Outline, uncachedAgain.Outline);
            Assert.Equal(full.Full.Items, uncached.Full.Items);
            Assert.Equal(full.Outline.Items, uncached.Outline.Items);
            hit = await ReadAsync("read:restricted");
            Assert.Same(full.Full, hit.Full);
            Assert.Same(full.Outline, hit.Outline);

            var saved = await site.Content.SaveAsync(new ContentDraft("post") { Title = "新增公开", Status = ContentStatus.Published }, Ct);
            Assert.False(saved.Vetoed);
            var changed = await ReadAsync("read:restricted");
            Assert.NotSame(full.Full, changed.Full);
            Assert.NotSame(full.Outline, changed.Outline);
            Assert.Equal(3, changed.Full.Total);
            Assert.Equal(3, changed.Outline.Total);
            changed = await ReadAsync("read:public");
            Assert.NotSame(limited.Full, changed.Full);
            Assert.NotSame(limited.Outline, changed.Outline);
            Assert.Equal(2, changed.Full.Total);
            Assert.Equal(changed.Full.Items.Select(static c => c.Id), changed.Outline.Items.Select(static c => c.Id));
        }
        finally
        {
            accessor.HttpContext = null;
        }

        // 原身份断言结束后再扩充同站数据，避免令牌和原有总数干扰集合查询。
        var users = await TestUsers.CreateAsync(site, Ct);
        var author = users.Author.GetUserId()!.Value;
        var editor = users.Editor.GetUserId()!.Value;
        var admin = users.Admin.GetUserId()!.Value;
        async Task<Content> SaveAsync(ContentDraft draft)
        {
            var result = await site.Content.SaveAsync(draft, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.Content!;
        }

        ContentDraft Page(string title, long owner, long? parent = null) => new("page")
        {
            Title = title,
            AuthorId = owner,
            ParentId = parent,
            Status = ContentStatus.Published,
            PublishedAt = factory.Fixture.Clock.GetUtcNow(),
        };
        var parentA = await SaveAsync(Page("父甲", admin));
        var parentB = await SaveAsync(Page("父乙", admin));
        var root = await SaveAsync(Page("独立根", author));
        var childA = await SaveAsync(Page("甲作者子页", author, parentA.Id));
        var childB = await SaveAsync(Page("乙作者子页", editor, parentB.Id));
        var childC = await SaveAsync(Page("第三作者子页", admin, parentA.Id));
        var pages = ContentQuery.For("page").WithStatus(ContentStatus.Published) with { PageSize = 100 };

        async Task<(ContentPage Full, ContentOutlinePage Outline)> CheckAsync(ContentQuery intent, params long[] expected)
        {
            await using var scope = site.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var fullPage = await store.QueryAsync(intent, Ct);
            var outlinePage = await Assert.IsAssignableFrom<IContentOutlineStore>(store).QueryOutlineAsync(intent, Ct);
            Assert.Equal(expected.Order(), fullPage.Items.Select(static item => item.Id).Order());
            Assert.Equal(expected.Order(), outlinePage.Items.Select(static item => item.Id).Order());
            Assert.Equal(expected.Length, fullPage.Total);
            Assert.Equal(expected.Length, outlinePage.Total);
            var counts = await store.CountByStatusAsync(intent, Ct);
            Assert.Equal(expected.Length, counts.Values.Sum());
            if (expected.Length > 0)
                Assert.Equal(expected.Length, counts[ContentStatus.Published]);
            return (fullPage, outlinePage);
        }

        static void Same((ContentPage Full, ContentOutlinePage Outline) before, (ContentPage Full, ContentOutlinePage Outline) after)
        {
            Assert.Same(before.Full, after.Full);
            Assert.Same(before.Outline, after.Outline);
        }

        static void Different((ContentPage Full, ContentOutlinePage Outline) before, (ContentPage Full, ContentOutlinePage Outline) after)
        {
            Assert.NotSame(before.Full, after.Full);
            Assert.NotSame(before.Outline, after.Outline);
        }

        var authorsQuery = pages with { AuthorIds = [author, editor] };
        var authors = await CheckAsync(authorsQuery, root.Id, childA.Id, childB.Id);
        Same(authors, await CheckAsync(authorsQuery with { AuthorIds = [editor, author, editor] }, root.Id, childA.Id, childB.Id));
        Different(authors, await CheckAsync(authorsQuery with { AuthorIds = [author] }, root.Id, childA.Id));
        await CheckAsync(authorsQuery with { AuthorId = editor }, childB.Id);
        await CheckAsync(authorsQuery with { AuthorId = admin });
        await CheckAsync(pages with { AuthorIds = [] }, parentA.Id, parentB.Id, root.Id, childA.Id, childB.Id, childC.Id);
        await CheckAsync(pages with { AuthorIds = [-1] });

        var parentsQuery = pages with { ParentIds = [parentA.Id, parentB.Id] };
        var parents = await CheckAsync(parentsQuery, childA.Id, childB.Id, childC.Id);
        Same(parents, await CheckAsync(parentsQuery with { ParentIds = [parentB.Id, parentA.Id, parentA.Id] }, childA.Id, childB.Id, childC.Id));
        Different(parents, await CheckAsync(parentsQuery with { ParentIds = [parentA.Id] }, childA.Id, childC.Id));
        await CheckAsync(parentsQuery with { ParentId = parentB.Id }, childB.Id);
        await CheckAsync(pages with { ParentId = parentB.Id, ParentIds = [parentA.Id] });
        await CheckAsync(pages with { ParentIds = [0, parentB.Id] }, parentA.Id, parentB.Id, root.Id, childB.Id);
        await CheckAsync(pages with { ParentIds = [] }, parentA.Id, parentB.Id, root.Id, childA.Id, childB.Id, childC.Id);
        await CheckAsync(pages with { ParentIds = [-1] });
        await CheckAsync(authorsQuery with { ParentIds = [parentA.Id, parentB.Id] }, childA.Id, childB.Id);

        // 修改作者、父级分别验证已缓存的命中与空结果刷新。
        var editorOnly = authorsQuery with { AuthorIds = [editor] };
        var editorBefore = await CheckAsync(editorOnly, childB.Id);
        childA = await SaveAsync(childA.ToDraft() with { AuthorId = admin });
        Different(authors, await CheckAsync(authorsQuery, root.Id, childB.Id));
        childA = await SaveAsync(childA.ToDraft() with { AuthorId = editor });
        Different(editorBefore, await CheckAsync(editorOnly, childA.Id, childB.Id));
        var rootOnly = pages with { Ids = [childA.Id], ParentIds = [0] };
        var rootBefore = await CheckAsync(rootOnly);
        childA = await SaveAsync(childA.ToDraft() with { ParentId = null });
        Different(parents, await CheckAsync(parentsQuery, childB.Id, childC.Id));
        Different(rootBefore, await CheckAsync(rootOnly, childA.Id));

        var category = await site.Terms.SaveAsync(new TermDraft("category") { Name = "集合甲", Slug = "set-a" }, Ct);
        var otherCategory = await site.Terms.SaveAsync(new TermDraft("category") { Name = "集合乙", Slug = "set-b" }, Ct);
        Assert.False(category.Vetoed);
        Assert.False(otherCategory.Vetoed);
        var categoryId = category.Term!.Id;
        var tag = await site.Terms.SaveAsync(new TermDraft(PostsPlugin.TagTaxonomy) { Name = "集合标签甲", Slug = "set-tag-a" }, Ct);
        var otherTag = await site.Terms.SaveAsync(new TermDraft(PostsPlugin.TagTaxonomy) { Name = "集合标签乙", Slug = "set-tag-b" }, Ct);
        Assert.False(tag.Vetoed);
        Assert.False(otherTag.Vetoed);
        ContentDraft Post(string title, string format, long? categoryTerm = null) => new("post")
        {
            Title = title,
            Status = ContentStatus.Published,
            Format = format,
            AuthorId = author,
            PublishedAt = factory.Fixture.Clock.GetUtcNow(),
            Terms = categoryTerm is { } id ? new Dictionary<string, IReadOnlyList<long>>
            {
                ["category"] = [id],
                [PostsPlugin.TagTaxonomy] = [id == categoryId ? tag.Term!.Id : otherTag.Term!.Id],
            } : new Dictionary<string, IReadOnlyList<long>>(),
        };
        var standard = await SaveAsync(Post("标准形式", PostFormats.Standard, categoryId));
        var gallery = await SaveAsync(Post("相册形式", "gallery", categoryId));
        var quote = await SaveAsync(Post("引语形式", "quote", otherCategory.Term!.Id));
        var bare = await SaveAsync(Post("无分类标准形式", PostFormats.Standard));
        Assert.False(standard.Terms.ContainsKey(PostFormats.Taxonomy));
        var galleryId = Assert.Single(gallery.Terms[PostFormats.Taxonomy]);
        var postQuery = ContentQuery.For("post").WithStatus(ContentStatus.Published) with { Ids = [standard.Id, gallery.Id, quote.Id, bare.Id] };
        var formatFilter = new TermFilter(PostFormats.Taxonomy, [], [galleryId], IncludeChildren: false) { MatchUnassigned = true };
        var formatsQuery = postQuery with { TermFilters = [formatFilter] };
        var formats = await CheckAsync(formatsQuery, standard.Id, gallery.Id, bare.Id);
        Same(formats, await CheckAsync(formatsQuery, standard.Id, gallery.Id, bare.Id));
        var assignedOnly = await CheckAsync(postQuery with { TermFilters = [formatFilter with { MatchUnassigned = false }] }, gallery.Id);
        Different(formats, assignedOnly);
        Same(formats, await CheckAsync(formatsQuery, standard.Id, gallery.Id, bare.Id));
        await CheckAsync(postQuery with { TermFilters = [formatFilter with { Exclude = true }] }, quote.Id);
        await CheckAsync(postQuery with { TermFilters = [formatFilter with { MatchUnassigned = false, Exclude = true }] }, standard.Id, quote.Id, bare.Id);
        var categoryFilter = new TermFilter("category", [], [categoryId], IncludeChildren: false);
        await CheckAsync(postQuery with { TermFilters = [formatFilter, categoryFilter] }, standard.Id, gallery.Id);

        // 分类会自动补默认项；标签无默认项，用它证明通用分类法的无关联语义。
        var tagFilter = new TermFilter(PostsPlugin.TagTaxonomy, [], [tag.Term!.Id], IncludeChildren: false) { MatchUnassigned = true };
        await CheckAsync(postQuery with { TermFilters = [tagFilter] }, standard.Id, gallery.Id, bare.Id);
        await CheckAsync(postQuery with { TermFilters = [tagFilter with { Exclude = true }] }, quote.Id);
        await CheckAsync(postQuery with { TermFilters = [new TermFilter(PostsPlugin.TagTaxonomy, [], [], IncludeChildren: false) { MatchUnassigned = true }] }, bare.Id);

        // standard 经正式保存入口清除原 post-format 关联，随后查询必须失效。
        quote = await SaveAsync(quote.ToDraft() with { Format = PostFormats.Standard });
        Assert.False(quote.Terms.ContainsKey(PostFormats.Taxonomy));
        Different(formats, await CheckAsync(formatsQuery, standard.Id, gallery.Id, quote.Id, bare.Id));
        gallery = await SaveAsync(gallery.ToDraft() with { Format = "quote" });
        Different(assignedOnly, await CheckAsync(postQuery with { TermFilters = [formatFilter with { MatchUnassigned = false }] }));
        await CheckAsync(formatsQuery, standard.Id, quote.Id, bare.Id);
    }
}

public sealed class ScopedQueryPlugin : Plugin
{
    public override void Configure(IShellBuilder shell) =>
        shell.Hooks.Filter(ContentQueryHooks.Expression, static (rows, context) =>
            context.User.HasClaim(NetPressClaims.TokenScopes, "read:restricted") ? rows : rows.Where(static row => row.Title != "受限"), id: "scope");
}
