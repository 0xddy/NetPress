using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Themes;
using NetPress.Modules.Posts;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站验证文章术语关联、查询隔离、绑定预览、主题变体与原生公开 WXR 往返。</summary>
public sealed class PostTermsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 文章术语仅显示当前关联且预览绑定和公开迁移保留配置()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(PostTermsTaxonomiesPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var admin = users.Admin.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var terms = services.GetRequiredService<ITermStore>();
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var alpha = (await terms.SaveAsync(new TermDraft("category") { Name = "Alpha & first", Slug = "post-terms-alpha" }, Ct)).Term!;
        var beta = (await terms.SaveAsync(new TermDraft("category") { Name = "beta", Slug = "post-terms-beta" }, Ct)).Term!;
        var other = (await terms.SaveAsync(new TermDraft("category") { Name = "Other owner only", Slug = "post-terms-other" }, Ct)).Term!;
        var tag = (await terms.SaveAsync(new TermDraft("tag") { Name = "文章标签", Slug = "post-terms-tag" }, Ct)).Term!;
        var extra = (await terms.SaveAsync(new TermDraft("post-terms-extra") { Name = "公开自定义", Slug = "post-terms-extra-item" }, Ct)).Term!;
        var hidden = (await terms.SaveAsync(new TermDraft("post-terms-hidden") { Name = "隐藏关联", Slug = "post-terms-hidden-item" }, Ct)).Term!;
        var imported = new HtmlBlockConverter().Convert("""
            <!-- wp:post-terms {"term":"category","separator":" | ","prefix":"<strong>分类：</strong>","suffix":"<em>结束</em>","textAlign":"right","className":"is-style-pill custom-post-terms","metadata":{"name":"文章分类项"},"style":{"spacing":{"padding":{"top":"12px"}}}} /-->
            <!-- wp:post-terms {"term":"post_tag","prefix":"标签："} /-->
            <!-- wp:post-terms {"term":"post-terms-extra"} /-->
            """);
        var saved = await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "PostTermsScene A",
            Slug = "post-terms-owner",
            AuthorId = admin,
            Status = ContentStatus.Published,
            Body = imported,
            Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [beta.Id, alpha.Id], ["tag"] = [tag.Id], ["post-terms-extra"] = [extra.Id], ["post-terms-hidden"] = [hidden.Id] },
        }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        var owner = saved.Content!;
        var second = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "PostTermsScene B",
            Slug = "post-terms-second",
            AuthorId = admin,
            Status = ContentStatus.Published,
            Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [other.Id] },
        }, Ct)).Content!;
        var empty = (await contents.SaveAsync(new ContentDraft("post") { Title = "无关联", AuthorId = admin }, Ct)).Content!;
        var options = Options(owner.Id);
        var result = await renderer.RenderBlockAsync(imported.Blocks[0], options, Ct);
        using (var document = Parse(result.Html.Value))
        {
            var root = document.QuerySelector(".np-post-terms.taxonomy-category.is-style-pill.custom-post-terms.has-text-align-right");
            Assert.NotNull(root);
            Assert.Contains("padding-top:12px", root.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Equal([alpha.Name, beta.Name], root.QuerySelectorAll("a").Select(static item => item.TextContent));
            Assert.Equal(["/category/post-terms-alpha", "/category/post-terms-beta"], root.QuerySelectorAll("a").Select(static item => item.GetAttribute("href")));
            Assert.All(root.QuerySelectorAll("a"), static item => Assert.Equal("tag", item.GetAttribute("rel")));
            Assert.Equal(" | ", root.QuerySelector(".np-post-terms__separator")!.TextContent);
            Assert.Equal("分类：", root.QuerySelector(".np-post-terms__prefix strong")!.TextContent);
            Assert.Equal("结束", root.QuerySelector(".np-post-terms__suffix em")!.TextContent);
        }
        Assert.Contains("term:" + alpha.Id.ToString(CultureInfo.InvariantCulture), result.CacheTags);
        foreach (var separator in new[] { "", "0" })
        {
            using var document = Parse((await renderer.RenderBlockAsync(Terms(new { term = "category", separator }), options, Ct)).Html.Value);
            Assert.Equal(" ", document.QuerySelector(".np-post-terms__separator")!.TextContent);
        }
        using (var document = Parse((await renderer.RenderBlockAsync(Terms(new { term = "category", separator = "<script>x</script>", prefix = "<strong>安全</strong><script>bad()</script>", suffix = "<img src=x onerror=bad()><em>后缀</em>" }), options, Ct)).Html.Value))
        {
            Assert.Null(document.QuerySelector("script, [onerror]"));
            Assert.NotNull(document.QuerySelector(".np-post-terms__prefix strong"));
            Assert.NotNull(document.QuerySelector(".np-post-terms__suffix em"));
            Assert.Equal("<script>x</script>", document.QuerySelector(".np-post-terms__separator")!.TextContent);
        }
        foreach (var term in new[] { "post-terms-hidden", "missing" })
            Assert.Equal("", (await renderer.RenderBlockAsync(Terms(new { term }), options, Ct)).Html.Value);
        Assert.Equal("", (await renderer.RenderBlockAsync(Terms(new { term = "category" }), cancellationToken: Ct)).Html.Value);
        Assert.Equal("", (await renderer.RenderBlockAsync(Terms(new { term = "tag" }), Options(empty.Id), Ct)).Html.Value);
        using (var document = Parse((await renderer.RenderBlockAsync(imported.Blocks[1], options, Ct)).Html.Value))
            Assert.Equal("/tag/post-terms-tag", Assert.Single(document.QuerySelectorAll("a")).GetAttribute("href"));
        using (var document = Parse((await renderer.RenderBlockAsync(imported.Blocks[2], options, Ct)).Html.Value))
            Assert.Equal("/post-terms-extra/post-terms-extra-item", Assert.Single(document.QuerySelectorAll("a")).GetAttribute("href"));

        var bound = Terms(new { term = "tag", separator = " / ", suffix = "固定后缀" });
        bound.Id = "post-terms-bound";
        bound.Bindings = new Dictionary<string, BlockBinding>
        {
            ["prefix"] = new() { Source = BlockBindingSources.Content, Args = JsonSerializer.SerializeToElement(new { key = "title" }) },
            ["separator"] = new() { Source = BlockBindingSources.Content, Args = JsonSerializer.SerializeToElement(new { key = "title" }) },
        };
        var preview = await renderer.RenderBlockAsync(bound, Options(empty.Id, preview: true), Ct);
        Assert.Equal("", preview.Html.Value);
        var snapshot = Assert.Single(preview.BindingValues!.Value.EnumerateArray());
        Assert.Equal(bound.Id, snapshot.GetProperty("blockId").GetString());
        Assert.Equal(empty.Id, snapshot.GetProperty("contentId").GetInt64());
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("termId").ValueKind);
        Assert.Equal("prefix", Assert.Single(snapshot.GetProperty("values").EnumerateObject()).Name);
        Assert.Equal(empty.Title, snapshot.GetProperty("values").GetProperty("prefix").GetString());
        Assert.Null((await renderer.RenderBlockAsync(bound, options, Ct)).BindingValues);
        var apiPreview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = bound, context = new { contentId = empty.Id, contentType = "post" } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, apiPreview.StatusCode);
        Assert.Equal(empty.Title, Assert.Single(ApiClient.Json(apiPreview).GetProperty("bindingValues").EnumerateArray()).GetProperty("values").GetProperty("prefix").GetString());

        bound.Attrs = JsonSerializer.SerializeToElement(new { term = "category", separator = " / ", suffix = "固定后缀" });

        var query = new BlockTree { Blocks = [new Block { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { search = "PostTermsScene", perPage = 10, sticky = "ignore", orderBy = "title", order = "asc" }), Children = [new Block { Type = "core/post-template", Children = [new Block { Type = "core/post-title" }, bound] }] }] };
        var loop = await renderer.RenderDocumentAsync(query, new BlockRenderOptions { Preview = true }, Ct);
        using (var document = Parse(loop.Html.Value))
        {
            var rows = document.QuerySelectorAll(".np-post-template > li");
            Assert.Equal(2, rows.Length);
            Assert.Equal([alpha.Name, beta.Name], rows[0].QuerySelectorAll(".np-post-terms a").Select(static item => item.TextContent));
            Assert.Equal(other.Name, Assert.Single(rows[1].QuerySelectorAll(".np-post-terms a")).TextContent);
            Assert.Equal(owner.Title, rows[0].QuerySelector(".np-post-terms__prefix")!.TextContent);
            Assert.Equal(second.Title, rows[1].QuerySelector(".np-post-terms__prefix")!.TextContent);
        }
        Assert.Equal([owner.Id, second.Id], loop.BindingValues!.Value.EnumerateArray().Select(static item => item.GetProperty("contentId").GetInt64()));
        Assert.Null((await renderer.RenderDocumentAsync(query, cancellationToken: Ct)).BindingValues);

        // 仍委托真实存储，只记录关联读取次数，确认共享范围严格限于这次渲染。
        var countedTerms = DispatchProxy.Create<ITermStore, PostTermsStoreProbe>();
        var probe = (PostTermsStoreProbe)countedTerms;
        probe.Inner = terms;
        var countedRenderer = new CoreBlockRenderer(services.GetRequiredService<IBlockRegistry>(), new PostTermsServices(services, countedTerms));
        var pair = new BlockTree { Blocks = [Terms(new { term = "category" }), Terms(new { term = "tag" })] };
        await countedRenderer.RenderAsync(pair, options, Ct);
        Assert.Equal(1, probe.SingleReads);
        Assert.Equal(0, probe.BatchReads);
        await countedRenderer.RenderAsync(pair, options, Ct);
        Assert.Equal(2, probe.SingleReads);
        query.Blocks[0].Children[0].Children = pair.Blocks;
        await countedRenderer.RenderAsync(query, cancellationToken: Ct);
        Assert.Equal(2, probe.SingleReads);
        Assert.Equal(1, probe.BatchReads);
        await countedRenderer.RenderAsync(query, cancellationToken: Ct);
        Assert.Equal(2, probe.SingleReads);
        Assert.Equal(2, probe.BatchReads);

        var definitionsResponse = await ApiClient.GetAsync(site, "/api/v1/blocks", users.Admin, cancellationToken: Ct);
        Assert.Equal(200, definitionsResponse.StatusCode);
        var definition = ApiClient.Json(definitionsResponse).GetProperty("items").EnumerateArray().Single(static item => item.GetProperty("name").GetString() == "core/post-terms");
        var variations = definition.GetProperty("variations").EnumerateArray().ToArray();
        Assert.Equal("category", Assert.Single(variations, static item => item.GetProperty("isDefault").GetBoolean()).GetProperty("name").GetString());
        Assert.Contains(variations, static item => item.GetProperty("attributes").GetProperty("term").GetString() == "post-terms-extra");
        Assert.DoesNotContain(variations, static item => item.GetProperty("name").GetString() == "post-terms-hidden");
        Assert.Contains(definition.GetProperty("styles").EnumerateArray(), static item => item.GetProperty("name").GetString() == "pill");
        Assert.Equal("aurora", Assert.Single(services.GetRequiredService<IBlockStyleRegistry>().For("core/post-terms"), static item => item.Name == "pill").PluginId);
        var visitor = await site.SendAsync("/post-terms-owner", Ct);
        Assert.Equal(200, visitor.StatusCode);
        using (var document = Parse(visitor.Body))
        {
            Assert.Equal([alpha.Name, beta.Name], document.QuerySelectorAll(".np-post-terms.taxonomy-category a").Select(static item => item.TextContent));
            Assert.NotNull(document.QuerySelector(".np-post-terms.taxonomy-tag a"));
        }

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == owner.Slug);
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Equal(3, markup.Split("<!-- wp:post-terms", StringSplitOptions.None).Length - 1);
        Assert.Contains("\"term\":\"post_tag\"", markup, StringComparison.Ordinal);
        Assert.Contains(" /-->", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<a", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("/category/post-terms-alpha", markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "post-terms-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = admin }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "post-terms-public", Ct))!;
        Assert.Equal(3, restored.Body.Blocks.Count);
        var restoredBlock = restored.Body.Blocks[0];
        Assert.Equal("core/post-terms", restoredBlock.Type);
        Assert.Equal("category", restoredBlock.GetString("term"));
        Assert.Equal("tag", restored.Body.Blocks[1].GetString("term"));
        Assert.Equal("post-terms-extra", restored.Body.Blocks[2].GetString("term"));
        Assert.Equal(" | ", restoredBlock.GetString("separator"));
        Assert.Equal("<strong>分类：</strong>", restoredBlock.GetString("prefix"));
        Assert.Equal("<em>结束</em>", restoredBlock.GetString("suffix"));
        Assert.Equal("pill", restoredBlock.GetString("style"));
        Assert.Equal("right", restoredBlock.GetString("textAlign"));
        Assert.Equal("文章分类项", restoredBlock.Attrs!.Value.GetProperty("metadata").GetProperty("name").GetString());
        Assert.DoesNotContain("/category/post-terms-alpha", restored.Body.ToJson(), StringComparison.Ordinal);
        var associations = await terms.ForContentAsync(restored.Id, Ct);
        Assert.Equal([alpha.Id, beta.Id], associations["category"].Select(static term => term.Id).Order());
        Assert.Equal(tag.Id, Assert.Single(associations["tag"]).Id);
        Assert.Equal(extra.Id, Assert.Single(associations["post-terms-extra"]).Id);
        using (var document = Parse((await renderer.RenderAsync(restored.Body, Options(restored.Id), Ct)).Value))
        {
            Assert.Contains("padding-top:12px", document.QuerySelector(".np-post-terms.is-style-pill")!.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Equal([alpha.Name, beta.Name], document.QuerySelectorAll(".taxonomy-category a").Select(static element => element.TextContent));
        }

        // 同一个真实站点切换语言，主题 JSON 译文与核心分类法译文使用各自来源。
        var siteStore = site.Services.GetRequiredService<SiteStore>();
        var current = (await siteStore.LoadAsync(Ct))!;
        await siteStore.SaveAsync(current.Name, current.PrimaryUrl, "en-US", current.TimeZone, current.Description, Ct);
        site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
        var english = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/blocks", users.Admin, cancellationToken: Ct))
            .GetProperty("items").EnumerateArray().Single(static item => item.GetProperty("name").GetString() == "core/post-terms");
        Assert.Equal("Pill", Assert.Single(english.GetProperty("styles").EnumerateArray(), static item => item.GetProperty("name").GetString() == "pill").GetProperty("label").GetString());
        Assert.Equal("Default", Assert.Single(english.GetProperty("styles").EnumerateArray(), static item => item.GetProperty("name").GetString() == "default").GetProperty("label").GetString());
        var categoryVariation = Assert.Single(english.GetProperty("variations").EnumerateArray(), static item => item.GetProperty("name").GetString() == "category");
        Assert.Contains("Display a list", categoryVariation.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("{0}", categoryVariation.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Null(services.GetRequiredService<IThemeTranslations>().Find("outside-active-theme", "药丸形状"));
    }

    private static Block Terms(object attrs) => new() { Type = "core/post-terms", Attrs = JsonSerializer.SerializeToElement(attrs) };
    private static BlockRenderOptions Options(long id, bool preview = false) => new() { Preview = preview, Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = id, [BlockContextKeys.ContentType] = "post" } };
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    private sealed class PostTermsServices(IServiceProvider services, ITermStore terms) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(ITermStore) ? terms
            : serviceType == typeof(IServiceScopeFactory) || serviceType == typeof(IHttpContextAccessor) ? null
            : services.GetService(serviceType);
    }

    /// <summary>代理真实术语存储以记录单篇和查询页的关联读取次数。</summary>
    public class PostTermsStoreProbe : DispatchProxy
    {
        /// <summary>真实站点中的术语存储。</summary>
        public ITermStore Inner { get; set; } = null!;
        /// <summary>单篇关联读取次数。</summary>
        public int SingleReads { get; private set; }
        /// <summary>查询页关联读取次数。</summary>
        public int BatchReads { get; private set; }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(ITermStore.ForContentAsync))
                SingleReads++;
            if (targetMethod.Name == nameof(ITermStore.ForContentsAsync))
                BatchReads++;
            return targetMethod.Invoke(Inner, args);
        }
    }
}

/// <summary>提供公开自定义分类法及内部分类法，覆盖动态变体的可见性边界。</summary>
public sealed class PostTermsTaxonomiesPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        shell.Taxonomies.Add("post-terms-extra", static taxonomy => taxonomy.Label("公开文章术语").Public("post-terms-extra").For("post"));
        shell.Taxonomies.Add("post-terms-hidden", static taxonomy => taxonomy.Label("隐藏文章术语").Internal().HideFromAdmin().For("post"));
    }
}
