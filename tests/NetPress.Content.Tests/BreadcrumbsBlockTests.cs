using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Themes;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站贯通原生面包屑层级、请求优先级、未保存快照、安全边界和动态迁移。</summary>
public sealed class BreadcrumbsBlockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 面包屑按外层请求和草稿快照生成安全有界路径且迁移后仍可编辑()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(BreadcrumbsScenePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var terms = services.GetRequiredService<ITermStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var router = services.GetRequiredService<IPermalinkRouter>();
        var definition = Assert.Single(services.GetRequiredService<IBlockRegistry>().All, item => item.Name == "core/breadcrumbs");
        Assert.Equal(BlockContent.None, definition.Content);
        var root = await SaveAsync("根页面", "crumb-root");
        var parent = await SaveAsync("父页面", "crumb-parent", root.Id);
        var current = await SaveAsync("当前页面", "crumb-current", parent.Id);
        var alternate = await SaveAsync("新父页面", "crumb-alternate");
        var secretDraft = await SaveAsync("秘密草稿", "crumb-draft", status: ContentStatus.Draft);
        var secretPrivate = await SaveAsync("秘密私有", "crumb-private", status: ContentStatus.Private);
        var taxRoot = await TermAsync("topic", "祖分类", "crumb-topic-root");
        var taxChild = await TermAsync("topic", "A分类", "crumb-topic-child", taxRoot.Id);
        var taxOther = await TermAsync("topic", "Z分类", "crumb-topic-other");
        var secondary = await TermAsync("secondary", "次分类", "crumb-secondary");
        var assigned = new Dictionary<string, IReadOnlyList<long>> { ["topic"] = [taxOther.Id, taxChild.Id], ["secondary"] = [secondary.Id] };
        var hierarchical = current with { Type = "crumb-page", Terms = assigned };
        using (var trail = await RenderAsync(current))
            AssertTrail(trail, "首页", "根页面", "父页面", "当前页面");
        using (var changed = await RenderAsync(current with { ParentId = alternate.Id }))
            AssertTrail(changed, "首页", "新父页面", "当前页面");
        Assert.Equal(parent.Id, (await contents.GetAsync(current.Id, Ct))!.ParentId);
        using (var noHome = await RenderAsync(current, new { showHomeItem = false }))
            AssertTrail(noHome, "根页面", "父页面", "当前页面");
        using (var noCurrent = await RenderAsync(current, new { showCurrentItem = false }))
            AssertTrail(noCurrent, "首页", "根页面", "父页面");
        using (var tax = await RenderAsync(hierarchical, new { prefersTaxonomy = true }))
            AssertTrail(tax, "首页", "祖分类", "A分类", "当前页面");
        using (var hierarchy = await RenderAsync(hierarchical))
            AssertTrail(hierarchy, "首页", "根页面", "父页面", "当前页面");
        using (var fallback = await RenderAsync(hierarchical with { Terms = new Dictionary<string, IReadOnlyList<long>> { ["secondary"] = [secondary.Id] } }, new { prefersTaxonomy = true }))
            AssertTrail(fallback, "首页", "次分类", "当前页面");
        foreach (var secret in new[] { secretDraft, secretPrivate })
        {
            using var hidden = await RenderAsync(current with { ParentId = secret.Id });
            Assert.DoesNotContain(secret.Title, hidden.Body!.TextContent, StringComparison.Ordinal);
        }
        using (var self = await RenderAsync(current with { ParentId = current.Id }))
            AssertTrail(self, "首页", "当前页面");
        var descendant = await SaveAsync("后代页面", "crumb-descendant", current.Id);
        using (var draftCycle = await RenderAsync(current with { ParentId = descendant.Id }))
            AssertTrail(draftCycle, "首页", "后代页面", "当前页面");
        using (var safe = await RenderAsync(current with { Title = "<strong>安全</strong><script>bad()</script><img src=x onerror=bad()>" }, new { separator = "\";background:url(javascript:bad())\n</style><script>bad()</script>" }))
        {
            Assert.NotNull(safe.QuerySelector("strong"));
            Assert.Null(safe.QuerySelector("script, img, style"));
            Assert.Null(safe.QuerySelector("[onerror]"));
            var style = safe.QuerySelector("nav")!.GetAttribute("style")!;
            Assert.DoesNotContain("background:", style, StringComparison.Ordinal);
            Assert.Contains("\\22 ", style, StringComparison.Ordinal);
        }
        // 自定义旧存储没有祖先投影时，循环和超深链也必须有界。
        var boundedStore = DispatchProxy.Create<IContentStore, BoundedStore>();
        var bounded = (BoundedStore)(object)boundedStore;
        bounded.Sample = root;
        var boundedServices = new StoreServices(services, boundedStore);
        var boundedContent = current with { Id = 9000, ParentId = 1000 };
        var boundedContext = new Dictionary<string, object?> { [BlockContextKeys.Content] = boundedContent, [BlockContextKeys.ContentId] = boundedContent.Id, [BlockContextKeys.ContentType] = boundedContent.Type };
        using (var deep = Parse((await new BreadcrumbsBlock().RenderAsync(new BlockRenderContext(Crumb(), definition, [], boundedContext, boundedServices, Ct, options: new BlockRenderOptions { Preview = true }))).Value))
        {
            Assert.Equal(256, bounded.Queries);
            Assert.Equal(258, deep.QuerySelectorAll("li").Length);
            Assert.Equal("节点1255", deep.QuerySelectorAll("li")[1].TextContent);
        }
        foreach (var unsafeUrl in new[] { "javascript:bad()", "data:text/html,bad", "//evil.example/path", "\\evil.example/path" })
        {
            var unsafeRouter = DispatchProxy.Create<ISlugPermalinkRouter, UnsafeRouter>();
            ((UnsafeRouter)(object)unsafeRouter).Inner = router;
            ((UnsafeRouter)(object)unsafeRouter).Url = unsafeUrl;
            bounded.Queries = 0;
            using var unsafeLinks = Parse((await new BreadcrumbsBlock().RenderAsync(new BlockRenderContext(Crumb(), definition, [], boundedContext, new StoreServices(services, boundedStore, unsafeRouter), Ct, options: new BlockRenderOptions { Preview = true }))).Value);
            Assert.Single(unsafeLinks.QuerySelectorAll("a"));
            Assert.Equal("/", unsafeLinks.QuerySelector("a")!.GetAttribute("href"));
            Assert.DoesNotContain(unsafeUrl, unsafeLinks.Body!.InnerHtml, StringComparison.Ordinal);
        }
        bounded.Cycle = true;
        bounded.Queries = 0;
        using (var cycle = Parse((await new BreadcrumbsBlock().RenderAsync(new BlockRenderContext(Crumb(), definition, [], boundedContext, boundedServices, Ct, options: new BlockRenderOptions { Preview = true }))).Value))
        {
            Assert.Equal(2, bounded.Queries);
            AssertTrail(cycle, "首页", "节点1001", "节点1000", "当前页面");
        }
        // 复杂固定链接必须读取祖先日期字段，不能由 slug 猜地址。
        var complexRoot = await SaveAsync("日期父级", "crumb-dated-root", type: "crumb-dated");
        var complexChild = await SaveAsync("日期子级", "crumb-dated-child", complexRoot.Id, type: "crumb-dated");
        using (var dated = await RenderAsync(complexChild))
            Assert.Equal(router.PermalinkFor(complexRoot), dated.QuerySelectorAll("li a")[^1].GetAttribute("href"));

        // 真实请求模板中的独立查询给面包屑传入文章，外层归档仍必须优先。
        var postTerms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [(await TermAsync("category", "文章分类", "crumb-category")).Id] };
        for (var index = 0; index < 3; index++)
            await SaveAsync("检索文章" + index, "crumb-post-" + index, type: "post", assignedTerms: postTerms);
        var archiveContent = await SaveAsync("类型内容", "crumb-entry", type: "crumb-entry");
        var options = services.GetRequiredService<ISiteOptions>();
        await options.SaveReadingAsync(new ReadingSettings { PostsPerPage = 1 }, Ct);
        await TemplatesAsync(Crumb(new { showOnHomePage = true }));
        using (var home = await RequestAsync("/"))
            AssertTrail(home, "首页");
        using (var homePage = await RequestAsync("/page/2"))
            Assert.Equal(2, homePage.QuerySelectorAll("main > nav li").Length);
        using (var search = await RequestAsync("/search?q=" + Uri.EscapeDataString("检索文章")))
        {
            Assert.Contains("检索文章", search.QuerySelector("main > nav")!.TextContent, StringComparison.Ordinal);
            Assert.Equal(search.QuerySelector("main > nav")!.TextContent, search.QuerySelector(".np-post-template nav")!.TextContent);
        }
        using (var missing = await RequestAsync("/crumb-no-such-page", 404))
            Assert.Equal(2, missing.QuerySelectorAll("main > nav li").Length);
        using (var category = await RequestAsync("/category/crumb-category"))
            AssertTrail(category, "首页", "文章分类");
        var at = factory.Fixture.Clock.GetUtcNow().AddDays(-2).ToOffset(TimeSpan.FromHours(8));
        using (var date = await RequestAsync($"/{at.Year}/{at.Month:00}/{at.Day:00}"))
        {
            Assert.Equal(4, date.QuerySelectorAll("main > nav li").Length);
            Assert.Equal($"/{at.Year}", date.QuerySelectorAll("main > nav li a")[1].GetAttribute("href"));
        }
        var user = (await services.GetRequiredService<IUserDirectory>().GetAsync(users.Admin.GetUserId()!.Value, Ct))!;
        using (var author = await RequestAsync(router.AuthorArchiveFor(user.Slug)))
            AssertTrail(author, "首页", user.DisplayName);
        using (var type = await RequestAsync(router.ArchiveFor(archiveContent.Type)!))
            AssertTrail(type, "首页", "类型归档");
        using (var paged = await RequestAsync("/category/crumb-category/page/2"))
        {
            Assert.Equal(3, paged.QuerySelectorAll("main > nav li").Length);
            Assert.Equal("/category/crumb-category", paged.QuerySelectorAll("main > nav a")[^1].GetAttribute("href"));
        }
        var front = await SaveAsync("静态首页", "crumb-front");
        var posts = await SaveAsync("文章目录", "crumb-blog");
        await options.SaveReadingAsync(new ReadingSettings { FrontPage = FrontPageMode.Page, FrontPageId = front.Id, PostsPageId = posts.Id, PostsPerPage = 1 }, Ct);
        using (var home = await RequestAsync("/"))
            AssertTrail(home, "首页");
        using (var blog = await RequestAsync("/crumb-blog"))
            AssertTrail(blog, "首页", "文章目录");
        using (var blogPage = await RequestAsync("/crumb-blog/page/2"))
            Assert.Equal(3, blogPage.QuerySelectorAll("main > nav li").Length);
        await TemplatesAsync(Crumb());
        using (var home = await RequestAsync("/"))
            Assert.Empty(home.QuerySelectorAll("main > nav"));

        // 编辑器预览只能使用传入的未保存父级与分类，不能写回正文。
        var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = Crumb(), context = new { contentId = current.Id, contentType = "page", draft = new { parentId = alternate.Id, title = "预览当前" } } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, preview.StatusCode);
        using (var draft = Parse(ApiClient.Json(preview).GetProperty("html").GetString()!))
            AssertTrail(draft, "首页", "新父页面", "预览当前");
        Assert.Equal(parent.Id, (await contents.GetAsync(current.Id, Ct))!.ParentId);

        foreach (var draftParent in new[] { new { title = "清除父级", parentId = (long?)null }, new { title = "默认父级", parentId = (long?)parent.Id } })
        {
            var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = Crumb(), context = new { contentId = current.Id, contentType = current.Type, draft = draftParent } }, users.Admin, cancellationToken: Ct);
            Assert.Equal(200, response.StatusCode);
            using var changed = Parse(ApiClient.Json(response).GetProperty("html").GetString()!);
            if (draftParent.parentId is null)
                AssertTrail(changed, "首页", "清除父级");
            else
                AssertTrail(changed, "首页", "根页面", "父页面", "默认父级");
        }
        var taxPage = await SaveAsync("预览分类页", "crumb-tax-preview", parent.Id, type: "crumb-page", assignedTerms: assigned);
        foreach (var selection in new[] { new Dictionary<string, IReadOnlyList<long>> { ["topic"] = [taxOther.Id] }, new Dictionary<string, IReadOnlyList<long>>() })
        {
            var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = Crumb(new { prefersTaxonomy = true }), context = new { contentId = taxPage.Id, contentType = taxPage.Type, draft = new { title = "未保存分类", terms = selection } } }, users.Admin, cancellationToken: Ct);
            Assert.Equal(200, response.StatusCode);
            using var selected = Parse(ApiClient.Json(response).GetProperty("html").GetString()!);
            if (selection.Count == 0)
                AssertTrail(selected, "首页", "分类目录", "当前");
            else
                AssertTrail(selected, "首页", "Z分类", "未保存分类");
        }
        Assert.Equal(taxChild.Id, (await contents.GetAsync(taxPage.Id, Ct))!.Terms["topic"][1]);

        var native = Assert.Single(new HtmlBlockConverter().Convert("""
            <!-- wp:breadcrumbs {"prefersTaxonomy":true,"separator":"→","showHomeItem":false,"showCurrentItem":false,"showOnHomePage":true,"anchor":"crumb-migrated","align":"wide","future":{"keep":7},"metadata":{"name":"路径迁移"},"style":{"spacing":{"padding":{"top":"12px"}}}} /-->
            """).Blocks);
        var migration = await SaveAsync("迁移页面", "crumb-migration", body: new BlockTree { Blocks = [native] });
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var xml = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace contentNs = "http://purl.org/rss/1.0/modules/content/";
        var item = xml.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == migration.Slug);
        xml.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(contentNs + "encoded")!.Value;
        Assert.Contains("<!-- wp:breadcrumbs ", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<nav", markup, StringComparison.Ordinal);
        foreach (var keepPrivate in new[] { true, false })
        {
            var incoming = new XDocument(xml);
            var restoredItem = Assert.Single(incoming.Descendants("item"));
            if (!keepPrivate)
                restoredItem.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            var slug = keepPrivate ? "crumb-private-roundtrip" : "crumb-public-roundtrip";
            restoredItem.Element(wp + "post_id")!.Value = "0";
            restoredItem.Element(wp + "post_name")!.Value = slug;
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(incoming.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId() }, Ct);
            Assert.Empty(report.Problems);
            var restored = (await contents.FindAsync("page", slug, Ct))!;
            var block = Assert.Single(restored.Body.Blocks);
            Assert.Equal("core/breadcrumbs", block.Type);
            foreach (var attribute in native.Attrs!.Value.EnumerateObject())
                Assert.True(JsonElement.DeepEquals(attribute.Value, block.Attrs!.Value.GetProperty(attribute.Name)), attribute.Name);
            Assert.False((await contents.SaveAsync(restored.ToDraft() with { Body = new BlockTree { Blocks = [Crumb(new { separator = "·" })] } }, Ct)).Vetoed);
            Assert.Equal("·", (await contents.GetAsync(restored.Id, Ct))!.Body.Blocks[0].GetString("separator"));
        }

        async Task<Content> SaveAsync(string title, string slug, long? parentId = null, string type = "page", string status = ContentStatus.Published, IReadOnlyDictionary<string, IReadOnlyList<long>>? assignedTerms = null, BlockTree? body = null)
        {
            var saved = await contents.SaveAsync(new ContentDraft(type) { Title = title, Slug = slug, ParentId = parentId, Status = status, PublishedAt = factory.Fixture.Clock.GetUtcNow().AddDays(-2), AuthorId = users.Admin.GetUserId(), Terms = assignedTerms ?? new Dictionary<string, IReadOnlyList<long>>(), Body = body ?? BlockTree.Empty }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return saved.Content!;
        }
        async Task<Term> TermAsync(string taxonomy, string name, string slug, long? parentId = null)
        {
            var saved = await terms.SaveAsync(new TermDraft(taxonomy) { Name = name, Slug = slug, ParentId = parentId }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return saved.Term!;
        }
        async Task<IHtmlDocument> RenderAsync(Content value, object? attrs = null) => Parse((await renderer.RenderBlockAsync(Crumb(attrs), new BlockRenderOptions { Preview = true, Context = new Dictionary<string, object?> { [BlockContextKeys.Content] = value, [BlockContextKeys.ContentId] = value.Id, [BlockContextKeys.ContentType] = value.Type } }, Ct)).Html.Value);
        async Task TemplatesAsync(Block breadcrumb)
        {
            var tree = new BlockTree { Blocks = [breadcrumb, new Block { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { perPage = 1 }), Children = [new Block { Type = "core/post-template", Children = [breadcrumb] }] }] };
            foreach (var name in new[] { "index", "home", "front-page", "page", "single", "archive", "search", "404", "date", "author", "taxonomy-category", "archive-crumb-entry" })
                Assert.False((await services.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/" + name + ".liquid", "<main>{% blocks '" + tree.ToJson() + "' %}</main>", Ct)).Vetoed);
        }
        async Task<IHtmlDocument> RequestAsync(string path, int status = 200)
        {
            var response = await site.SendAsync(path, Ct);
            Assert.Equal(status, response.StatusCode);
            return Parse(response.Body);
        }
    }

    private sealed class StoreServices(IServiceProvider inner, IContentStore store, IPermalinkRouter? router = null) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IContentStore) ? store : serviceType == typeof(IPermalinkRouter) && router is not null ? router : inner.GetService(serviceType);
    }

    /// <summary>仅替换祖先链接以验证渲染器的 URL 边界。</summary>
    public class UnsafeRouter : DispatchProxy
    {
        /// <summary>真实站点路由器。</summary>
        public IPermalinkRouter Inner { get; set; } = null!;
        /// <summary>恶意固定链接。</summary>
        public string Url { get; set; } = "";
        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name == nameof(ISlugPermalinkRouter.CanLinkBySlug) ? true : targetMethod.Name == nameof(IPermalinkRouter.PermalinkFor) ? Url : targetMethod.Invoke(Inner, args);
    }

    /// <summary>模拟旧存储的无限祖先链和循环，查询仍须携带已发布过滤。</summary>
    public class BoundedStore : DispatchProxy
    {
        /// <summary>真实站点内容作为不可变模板。</summary>
        public Content Sample { get; set; } = null!;
        /// <summary>是否返回两节点循环。</summary>
        public bool Cycle { get; set; }
        /// <summary>已执行查询次数。</summary>
        public int Queries { get; set; }
        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Assert.Equal(nameof(IContentStore.QueryAsync), targetMethod!.Name);
            var query = Assert.IsType<ContentQuery>(args![0]);
            Assert.Equal([ContentStatus.Published], query.Statuses);
            var id = Assert.Single(query.Ids!);
            Queries++;
            var value = Sample with { Id = id, ParentId = Cycle && id == 1001 ? 1000 : id + 1, Title = "节点" + id, Slug = "node-" + id };
            return Task.FromResult(new ContentPage([value], 1, 1, 1));
        }
    }

    private static Block Crumb(object? attrs = null) => new() { Type = "core/breadcrumbs", Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs) };
    private static IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);
    private static void AssertTrail(IHtmlDocument document, params string[] expected)
    {
        var nav = document.QuerySelector("main > nav") ?? document.QuerySelector("nav");
        Assert.NotNull(nav);
        Assert.Equal(expected, nav.QuerySelectorAll("li").Select(item => item.TextContent));
    }
}

/// <summary>仅经 SDK 注册多分类法、层级与复杂固定链接的面包屑场景。</summary>
public sealed class BreadcrumbsScenePlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        shell.ContentTypes.Add("crumb-page", type => type.Label("层级页面").Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Hierarchy).Public("/crumb-pages/{slug}").Taxonomies("topic", "secondary"));
        shell.ContentTypes.Add("crumb-dated", type => type.Label("日期页面").Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Hierarchy).Public("/crumb-dated/{year}/{monthnum}/{day}/{slug}"));
        shell.ContentTypes.Add("crumb-entry", type => type.Label("类型归档").Supports(ContentFeature.Title | ContentFeature.Body).Public("/crumb-entries/{slug}", "crumb-entries"));
        shell.Taxonomies.Add("topic", taxonomy => taxonomy.Label("主题").Hierarchical().Public("topic"));
        shell.Taxonomies.Add("secondary", taxonomy => taxonomy.Label("第二主题").Public("secondary"));
    }
}
