using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站验证邻接导航、请求标题、权限、轻量查询及原生动态迁移。</summary>
public sealed class PostNavigationQueryTitleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 导航按当前文章和权限选择邻居且查询标题与动态迁移保持原生语义()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(NavigationTitleScenePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var terms = services.GetRequiredService<ITermStore>();
        var registry = services.GetRequiredService<IBlockRegistry>();
        Assert.Contains(registry.All, static item => item.Name == "core/post-navigation-link");
        Assert.Contains(registry.All, static item => item.Name == "core/query-title");
        var typesResponse = await ApiClient.GetAsync(site, "/api/v1/types", users.Admin, cancellationToken: Ct);
        Assert.Equal(200, typesResponse.StatusCode);
        var definitions = ApiClient.Json(typesResponse).GetProperty("types").EnumerateArray().ToArray();
        Assert.Equal("单件", definitions.Single(static item => item.GetProperty("name").GetString() == "nav-item").GetProperty("itemLabel").GetString());
        Assert.False(string.IsNullOrEmpty(definitions.Single(static item => item.GetProperty("name").GetString() == "post").GetProperty("itemLabel").GetString()));
        Assert.False(string.IsNullOrEmpty(definitions.Single(static item => item.GetProperty("name").GetString() == "page").GetProperty("itemLabel").GetString()));

        var parent = (await terms.SaveAsync(new TermDraft("category") { Name = "归档 <img> &", Slug = "nav-parent" }, Ct)).Term!;
        var child = (await terms.SaveAsync(new TermDraft("category") { Name = "子项", Slug = "nav-child", ParentId = parent.Id }, Ct)).Term!;
        var imported = new HtmlBlockConverter().Convert("""
            <!-- wp:post-navigation-link {"type":"previous","label":"<strong>查看</strong> %title %date","showTitle":true,"linkLabel":true,"arrow":"chevron","taxonomy":"post_tag","textAlign":"right","className":"nav-custom","metadata":{"name":"导航","bindings":{"label":{"source":"core/post-meta","args":{"key":"nav-label"}}}},"future":{"x":7},"style":{"typography":{"fontSize":"22px"},"spacing":{"padding":{"top":"12px"}}}} /-->
            <!-- wp:query-title {"type":"archive","level":0,"levelOptions":[0,2,4,6],"showPrefix":false,"showSearchTerm":false,"textAlign":"center","metadata":{"name":"标题"},"future":[1,2],"style":{"color":{"text":"#123456"}}} /-->
            <!-- wp:post-navigation-link {"type":"future","arrow":"future","taxonomy":"future-tax","future":true} /-->
            <!-- wp:query-title {"type":"future","level":5} /-->
            """);
        Assert.Equal(4, imported.Blocks.Count);
        Assert.Equal("tag", imported.Blocks[0].GetString("taxonomy"));
        Assert.True(imported.Blocks[0].Attrs!.Value.TryGetProperty("wpBindingDeclarations", out _));
        var date = factory.Fixture.Clock.GetUtcNow().AddDays(-2);
        var first = await SaveAsync("First", "nav-first", parent.Id, new BlockTree { Blocks = [Nav(new { showTitle = true }), Nav(new { type = "previous" })] });
        var middle = await SaveAsync("Middle", "nav-middle", parent.Id, imported);
        var descendant = await SaveAsync("Child", "nav-descendant", child.Id);
        var last = await SaveAsync("Last <img> &", "nav-last", parent.Id);
        var ownPrivate = await SaveAsync("Private own", "nav-own", parent.Id, author: users.Author.GetUserId(), status: ContentStatus.Private);
        var otherPrivate = await SaveAsync("Private other", "nav-other", parent.Id, author: users.Editor.GetUserId(), status: ContentStatus.Private);
        var http = await site.SendAsync("/nav-first", Ct);
        Assert.Equal(200, http.StatusCode);
        using (var page = Parse(http.Body))
        {
            Assert.Equal("/nav-middle", page.QuerySelector(".np-block-post-navigation-link a")!.GetAttribute("href"));
            Assert.Empty(page.QuerySelector(".post-navigation-link-previous")!.Children);
        }

        var request = new RequestContext();
        var identity = new NavigationUser();
        var counted = DispatchProxy.Create<INavigationStore, NavigationStoreProbe>();
        var probe = (NavigationStoreProbe)counted;
        probe.Inner = contents;
        var renderer = new CoreBlockRenderer(registry, new NavigationServices(services, request, identity, counted));
        SetRequest(RouteKind.Singular, middle);
        using (var pair = Parse(await RenderAsync(new Block { Type = "core/group", Children = [Nav(new { type = "previous", showTitle = true }), Nav(new { showTitle = true })] }, middle)))
        {
            Assert.Equal(["/nav-first", "/nav-descendant"], pair.QuerySelectorAll("a").Select(static a => a.GetAttribute("href")));
            Assert.Equal(["prev", "next"], pair.QuerySelectorAll("a").Select(static a => a.GetAttribute("rel")));
        }
        Assert.True(probe.OutlineReads >= 2);
        Assert.Equal(0, probe.BodyQueries);
        Assert.Equal(0, probe.BodyReads);
        // 请求仍指向 middle，循环传入的 first 快照应成为导航起点。
        using (var currentItem = Parse(await RenderAsync(Nav(new { showTitle = true }), first)))
            Assert.Equal("/nav-middle", currentItem.QuerySelector("a")!.GetAttribute("href"));
        var outlinesBeforeRepeated = probe.OutlineReads;
        using (var repeated = Parse(await RenderAsync(new Block { Type = "core/group", Children = [Nav(new { showTitle = true }), Nav(new { showTitle = true })] }, middle)))
            Assert.Equal(["/nav-descendant", "/nav-descendant"], repeated.QuerySelectorAll("a").Select(static a => a.GetAttribute("href")));
        Assert.Equal(outlinesBeforeRepeated + 1, probe.OutlineReads);
        using (var direct = Parse(await RenderAsync(Nav(new { taxonomy = "category", showTitle = true }), middle)))
            Assert.Equal("/nav-last", direct.QuerySelector("a")!.GetAttribute("href"));
        Assert.False(Assert.Single(probe.LastQuery!.TermFilters).IncludeChildren);
        using (var noTerms = Parse(await RenderAsync(Nav(new { taxonomy = "tag" }), middle)))
            Assert.Empty(noTerms.QuerySelector("div")!.Children);
        using (var edge = Parse(await RenderAsync(Nav(new { type = "previous" }), first)))
            Assert.Empty(edge.QuerySelector("div")!.Children);
        using (var edge = Parse(await RenderAsync(Nav(), last)))
            Assert.Empty(edge.QuerySelector("div")!.Children);
        using (var safe = Parse(await RenderAsync(Nav(new { label = "<strong>%title</strong> %date<script>bad()</script>", arrow = "arrow" }), middle)))
        {
            Assert.NotNull(safe.QuerySelector("strong"));
            Assert.Null(safe.QuerySelector("script, img, [onerror]"));
            Assert.DoesNotContain("%date", safe.Body!.TextContent, StringComparison.Ordinal);
            Assert.Contains("hook", safe.QuerySelector("a")!.TextContent, StringComparison.Ordinal);
            Assert.Contains("→", safe.Body.TextContent, StringComparison.Ordinal);
        }
        Assert.True(probe.BodyQueries > 0);
        foreach (var linked in new[] { false, true })
        {
            using var label = Parse(await RenderAsync(Nav(new { label = "Outside", showTitle = true, linkLabel = linked }), middle));
            Assert.Equal(linked, label.QuerySelector("a .post-navigation-link__label") is not null);
            using var arrow = Parse(await RenderAsync(Nav(new { label = "Outside", showTitle = true, linkLabel = linked, arrow = "chevron" }), middle));
            Assert.Equal(linked, arrow.Body!.TextContent.Contains("Outside", StringComparison.Ordinal));
        }
        identity.Principal = users.Author;
        using (var own = Parse(await RenderAsync(Nav(new { showTitle = true }), last)))
            Assert.Equal("/nav-own", own.QuerySelector("a")!.GetAttribute("href"));
        using (var excluded = Parse(await RenderAsync(Nav(), ownPrivate)))
            Assert.Empty(excluded.QuerySelector("div")!.Children);
        identity.Principal = users.Admin;
        using (var allowed = Parse(await RenderAsync(Nav(), ownPrivate)))
            Assert.Equal("/nav-other", allowed.QuerySelector("a")!.GetAttribute("href"));
        identity.Principal = new ClaimsPrincipal();
        SetRequest(RouteKind.Archive);
        Assert.Equal("", await RenderAsync(Nav(), middle));
        Assert.Equal("", await RenderAsync(Nav(new { type = "future" }), middle));

        foreach (var attrs in new object[] { new { }, new { showTitle = true }, new { showTitle = true, linkLabel = true }, new { showTitle = true, label = "<em>Custom</em><script>x</script>", arrow = "arrow" } })
        {
            using var preview = Parse(await RenderAsync(Nav(attrs), middle, true));
            Assert.NotNull(preview.QuerySelector("a"));
            Assert.Null(preview.QuerySelector("script"));
        }
        foreach (var type in new[] { "archive", "search", "post-type", "future" })
            Assert.NotEmpty(await RenderAsync(Title(new { type }), middle, true));
        using (var paragraph = Parse(await RenderAsync(Title(new { type = "archive", level = 0, textAlign = "center", levelOptions = new[] { 0, 3, 5 } }), middle, true)))
            Assert.NotNull(paragraph.QuerySelector("p.np-block-query-title.has-text-align-center"));
        var termPreview = await renderer.RenderBlockAsync(Title(new { type = "archive", showPrefix = false }), new BlockRenderOptions
        {
            Preview = true,
            Context = new Dictionary<string, object?> { ["templateSlug"] = "taxonomy-category-nav-parent" },
        }, Ct);
        using (var archive = Parse(termPreview.Html.Value))
        {
            Assert.Equal(parent.Name, archive.QuerySelector("h1")!.TextContent);
            Assert.Null(archive.QuerySelector("img"));
        }
        using (var navigation = Parse(await RenderAsync(imported.Blocks[0], middle, true)))
        {
            var root = navigation.QuerySelector(".np-block-post-navigation-link.has-text-align-right.nav-custom");
            Assert.NotNull(root);
            Assert.Contains("font-size:22px", root.GetAttribute("style"), StringComparison.Ordinal);
        }
        using (var invalid = Parse(await RenderAsync(Title(new { type = "archive", level = 99 }), middle, true)))
            Assert.NotNull(invalid.QuerySelector("h6"));
        request.SetMain(new RouteValues { Kind = RouteKind.TermArchive, Path = "/category/nav-parent", Taxonomy = "category" }, new ContentPage([middle], 1, 10, 1), parent);
        using (var archive = Parse(await RenderAsync(Title(new { type = "archive" }), middle)))
        {
            Assert.Equal(parent.Name, archive.QuerySelector("span")!.TextContent);
            Assert.Null(archive.QuerySelector("img"));
        }
        using (var archive = Parse(await RenderAsync(Title(new { type = "archive", showPrefix = false }), middle)))
        {
            Assert.Equal(parent.Name, archive.QuerySelector("h1")!.TextContent);
            Assert.Null(archive.QuerySelector("span"));
        }
        Assert.NotEmpty(await RenderAsync(Title(new { type = "future" }), middle));
        Assert.Equal("", await RenderAsync(Title(), middle));
        var gallery = (await terms.SaveAsync(new TermDraft(PostFormats.Taxonomy) { Name = "自定义格式标题", Slug = "post-format-gallery" }, Ct)).Term!;
        request.SetMain(new RouteValues { Kind = RouteKind.TermArchive, Path = "/type/gallery", Taxonomy = PostFormats.Taxonomy }, new ContentPage([middle], 1, 10, 1), gallery);
        foreach (var prefix in new[] { false, true })
        {
            using var format = Parse(await RenderAsync(Title(new { type = "archive", showPrefix = prefix }), middle));
            Assert.Null(format.QuerySelector("span"));
            Assert.DoesNotContain(gallery.Name, format.Body!.TextContent, StringComparison.Ordinal);
            Assert.Equal("相册", format.QuerySelector("h1")!.TextContent);
        }
        request.SetMain(new RouteValues { Kind = RouteKind.Search, Path = "/", Search = "<img> & needle" }, ContentPage.Empty);
        using (var search = Parse(await RenderAsync(Title(new { type = "search" }), middle)))
        {
            Assert.Contains("<img> & needle", search.Body!.TextContent, StringComparison.Ordinal);
            Assert.Null(search.QuerySelector("img"));
        }
        Assert.DoesNotContain("needle", await RenderAsync(Title(new { type = "search", showSearchTerm = false }), middle), StringComparison.Ordinal);
        foreach (var (type, expected) in new[] { ("nav-item", "单件"), ("nav-fallback", "复数回退") })
        {
            var result = await renderer.RenderBlockAsync(Title(new { type = "post-type", showPrefix = false }), new BlockRenderOptions { Context = new Dictionary<string, object?> { [BlockContextKeys.Query] = new ContentQuery { Types = [type] } } }, Ct);
            using var title = Parse(result.Html.Value);
            Assert.Equal(expected, title.QuerySelector("h1")!.TextContent);
        }

        // 真正的公开导出再导入，移除 NetPress 私有备份，确保只靠原生注释重建。
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var document = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = document.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == middle.Slug);
        document.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Equal(4, markup.Split(" /-->", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("<div", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<h1", markup, StringComparison.Ordinal);
        Assert.Contains("post_tag", markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "nav-restored";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(document.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId() }, Ct);
        Assert.Empty(report.Problems);
        Assert.Equal(1, report.Contents);
        var restored = (await contents.FindAsync("post", "nav-restored", Ct))!;
        Assert.Equal(4, restored.Body.Blocks.Count);
        for (var index = 0; index < imported.Blocks.Count; index++)
        {
            Assert.Equal(imported.Blocks[index].Type, restored.Body.Blocks[index].Type);
            foreach (var field in imported.Blocks[index].Attrs!.Value.EnumerateObject())
                Assert.True(JsonElement.DeepEquals(field.Value, restored.Body.Blocks[index].Attrs!.Value.GetProperty(field.Name)), field.Name);
        }
        Assert.True(restored.Body.Blocks[0].Attrs!.Value.TryGetProperty("wpBindingDeclarations", out _));
        var siteStore = site.Services.GetRequiredService<SiteStore>();
        var siteInfo = (await siteStore.LoadAsync(Ct))!;
        await siteStore.SaveAsync(siteInfo.Name, siteInfo.PrimaryUrl, "en-US", siteInfo.TimeZone, siteInfo.Description, Ct);
        site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
        var englishTypes = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/types", users.Admin, cancellationToken: Ct)).GetProperty("types").EnumerateArray().ToArray();
        foreach (var (name, plural, singular) in new[] { ("post", "Posts", "Post"), ("page", "Pages", "Page") })
        {
            var definition = englishTypes.Single(item => item.GetProperty("name").GetString() == name);
            Assert.Equal(plural, definition.GetProperty("label").GetString());
            Assert.Equal(singular, definition.GetProperty("itemLabel").GetString());
        }

        async Task<Content> SaveAsync(string title, string slug, long term, BlockTree? body = null, long? author = null, string status = ContentStatus.Published)
        {
            var saved = await contents.SaveAsync(new ContentDraft("post") { Title = title, Slug = slug, AuthorId = author ?? users.Admin.GetUserId(), Status = status, PublishedAt = date, Body = body ?? BlockTree.Empty, Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [term] } }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return saved.Content!;
        }
        void SetRequest(RouteKind kind, Content? current = null) => request.SetMain(new RouteValues { Kind = kind, Path = "/", Types = ["post"] }, current is null ? ContentPage.Empty : new ContentPage([current], 1, 10, 1));
        async Task<string> RenderAsync(Block block, Content current, bool preview = false) => (await renderer.RenderBlockAsync(block, new BlockRenderOptions { Preview = preview, Context = new Dictionary<string, object?> { [BlockContextKeys.Content] = current, [BlockContextKeys.ContentId] = current.Id, [BlockContextKeys.ContentType] = current.Type } }, Ct)).Html.Value;
    }

    private static Block Nav(object? attrs = null) => new() { Type = "core/post-navigation-link", Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs) };
    private static Block Title(object? attrs = null) => new() { Type = "core/query-title", Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs) };
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    private sealed class NavigationServices(IServiceProvider inner, IRequestContext request, ICurrentUser user, IContentStore store) : IServiceProvider
    {
        public object? GetService(Type type) => type == typeof(IRequestContext) ? request : type == typeof(ICurrentUser) ? user : type == typeof(IContentStore) ? store : type == typeof(IServiceScopeFactory) || type == typeof(IHttpContextAccessor) ? null : inner.GetService(type);
    }

    private sealed class NavigationUser : ICurrentUser
    {
        public ClaimsPrincipal Principal { get; set; } = new();
        public bool IsAuthenticated => Principal.Identity?.IsAuthenticated == true;
        public long? Id => Principal.GetUserId();
        public ValueTask<User?> GetUserAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<User?>(null);
    }

    /// <summary>让存储探针保留轻量查询能力。</summary>
    public interface INavigationStore : IContentStore, IContentOutlineStore;

    /// <summary>仅记录读取路径，查询结果始终来自真实站点存储。</summary>
    public class NavigationStoreProbe : DispatchProxy
    {
        /// <summary>真实存储。</summary>
        public IContentStore Inner { get; set; } = null!;
        /// <summary>轻量读取次数。</summary>
        public int OutlineReads { get; private set; }
        /// <summary>正文查询次数。</summary>
        public int BodyQueries { get; private set; }
        /// <summary>单篇正文读取次数。</summary>
        public int BodyReads { get; private set; }
        /// <summary>最后一次查询配置。</summary>
        public ContentQuery? LastQuery { get; private set; }
        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(IContentOutlineStore.QueryOutlineAsync))
                OutlineReads++;
            if (targetMethod.Name == nameof(IContentStore.QueryAsync))
                BodyQueries++;
            if (targetMethod.Name == nameof(IContentStore.GetAsync))
                BodyReads++;
            if (args?.FirstOrDefault() is ContentQuery query)
                LastQuery = query;
            return targetMethod.Invoke(Inner, args);
        }
    }
}

/// <summary>为导航安全和单数标签提供真实站点注册。</summary>
public sealed class NavigationTitleScenePlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        shell.ContentTypes.Add("nav-item", static type => type.Label("复数").ItemLabel("单件").Supports(ContentFeature.Title | ContentFeature.Body).Public("/nav-items/{slug}", "nav-items"));
        shell.ContentTypes.Add("nav-fallback", static type => type.Label("复数回退").Supports(ContentFeature.Title | ContentFeature.Body).Public("/nav-fallback/{slug}"));
        shell.Hooks.Filter(ContentHooks.Title.For("post"), static (title, _) => title + " <img src=x onerror=bad()> & hook", id: "navigation-title-safe");
    }
}
