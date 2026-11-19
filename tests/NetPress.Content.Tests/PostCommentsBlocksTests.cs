using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Data;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Theming.Views;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站验证评论动态块、聚合范围、讨论关闭规则、真实页面缓存及公开迁移。</summary>
public sealed class PostCommentsBlocksTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 评论计数与链接按当前文章聚合且关闭预览缓存和公开迁移保持一致()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(PostCommentsScenePlugin)], cancellationToken: Ct);
        var principals = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var comments = services.GetRequiredService<ICommentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var settings = services.GetRequiredService<ISiteOptions>();
        var author = principals.Admin.GetUserId()!.Value;
        var tree = new HtmlBlockConverter().Convert("""
            <!-- wp:post-comments-count {"textAlign":"right","className":"is-style-custom count-extra","textColor":"primary","metadata":{"name":"评论数字"},"style":{"spacing":{"padding":{"top":"12px"}},"color":{"gradient":"linear-gradient(120deg,#123456,#abcdef)"},"typography":{"textDecoration":"underline"}}} /-->
            <!-- wp:post-comments-link {"textAlign":"center","className":"is-style-custom link-extra","metadata":{"name":"评论入口"},"style":{"color":{"background":"#abcdef"},"elements":{"link":{"color":{"text":"#123456"}}},"typography":{"fontSize":"19px"}}} /-->
            """);
        var first = await SaveAsync("CommentsScene A", "comments-first", tree);
        var second = await SaveAsync("CommentsScene B", "comments-second", new BlockTree());
        var pending = 0L;
        foreach (var status in CommentStatus.All)
        {
            var saved = await comments.SaveAsync(Draft(first.Id) with { Status = status }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            if (status == CommentStatus.Pending)
                pending = saved.Comment!.Id;
        }
        Assert.Equal(1, (await comments.CountsAsync([first.Id, second.Id], Ct))[first.Id]);
        Assert.False((await comments.CountsAsync([first.Id, second.Id], Ct)).ContainsKey(second.Id));

        var rendered = await renderer.RenderDocumentAsync(tree, Options(first), Ct);
        Assert.Contains("content:" + first.Id.ToString(CultureInfo.InvariantCulture), rendered.CacheTags);
        using (var document = Parse(rendered.Html.Value))
        {
            var count = document.QuerySelector(".np-post-comments-count.has-text-align-right.count-extra")!;
            Assert.Equal("1", count.TextContent);
            Assert.Contains("has-primary-color", count.ClassList);
            Assert.Contains("padding-top:12px", count.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("linear-gradient(120deg,#123456,#abcdef)", count.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("text-decoration:underline", count.GetAttribute("style"), StringComparison.Ordinal);
            var link = document.QuerySelector(".np-post-comments-link.has-text-align-center.link-extra")!;
            Assert.Contains("background-color:#abcdef", link.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("#123456", rendered.Html.Value, StringComparison.Ordinal);
            Assert.Equal("/comments-first#comments", link.QuerySelector("a")!.GetAttribute("href"));
            Assert.Contains(first.Title + " <img src=x onerror=bad()> & hook", link.QuerySelector(".screen-reader-text")!.TextContent, StringComparison.Ordinal);
            Assert.Null(link.QuerySelector("img, script, [onerror]"));
            Assert.Contains("有1条评论", link.TextContent, StringComparison.Ordinal);
        }
        using (var preview = Parse((await renderer.RenderAsync(tree, Options(first, preview: true), Ct)).Value))
        {
            var link = preview.QuerySelector(".np-post-comments-link a")!;
            Assert.Equal("1 条评论", link.TextContent);
            Assert.Equal("/comments-first#comments", link.GetAttribute("href"));
            Assert.Null(preview.QuerySelector(".screen-reader-text"));
            Assert.DoesNotContain(first.Title, preview.Body!.TextContent, StringComparison.Ordinal);
        }
        foreach (var block in tree.Blocks)
            Assert.Equal("", (await renderer.RenderBlockAsync(block, cancellationToken: Ct)).Html.Value);
        using (var preview = Parse((await renderer.RenderAsync(tree, new BlockRenderOptions { Preview = true }, Ct)).Value))
        {
            Assert.Equal("0", preview.QuerySelector(".np-post-comments-count")!.TextContent);
            Assert.DoesNotContain("text-decoration", preview.QuerySelector(".np-post-comments-count")!.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Equal("无评论", preview.QuerySelector("a")!.TextContent);
            Assert.Equal("#post-comments-link-pseudo-link", preview.QuerySelector("a")!.GetAttribute("href"));
            Assert.Null(preview.QuerySelector(".screen-reader-text"));
        }
        // 画布请求中，已保存的文章以固定链接为准，新文章使用占位链接。
        var group = new Block { Type = "core/group", Children = tree.Blocks };
        using (var savedZero = Parse(await PreviewAsync(group, new { contentId = second.Id, contentType = "post" })))
        {
            Assert.Equal("0", savedZero.QuerySelector(".np-post-comments-count")!.TextContent);
            Assert.Contains("text-decoration:underline", savedZero.QuerySelector(".np-post-comments-count")!.GetAttribute("style"), StringComparison.Ordinal);
            var link = savedZero.QuerySelector(".np-post-comments-link a")!;
            Assert.Equal("无评论", link.TextContent);
            Assert.Equal("/comments-second#comments", link.GetAttribute("href"));
            Assert.Null(savedZero.QuerySelector(".screen-reader-text"));
        }
        using (var newPost = Parse(await PreviewAsync(group, new { contentType = "post", draft = new { title = "新文章" } })))
        {
            Assert.Equal("0", newPost.QuerySelector(".np-post-comments-count")!.TextContent);
            Assert.DoesNotContain("text-decoration", newPost.QuerySelector(".np-post-comments-count")!.GetAttribute("style"), StringComparison.Ordinal);
            var link = newPost.QuerySelector(".np-post-comments-link a")!;
            Assert.Equal("无评论", link.TextContent);
            Assert.Equal("#post-comments-link-pseudo-link", link.GetAttribute("href"));
        }
        using (var draft = Parse(await PreviewAsync(Link(), new { contentId = first.Id, contentType = "post", draft = new { title = "尚未保存的标题" } })))
        {
            var link = draft.QuerySelector(".np-post-comments-link a")!;
            Assert.Equal("1 条评论", link.TextContent);
            Assert.Equal("/comments-first#comments", link.GetAttribute("href"));
            Assert.Null(draft.QuerySelector(".screen-reader-text"));
        }
        var draftContent = first with { Title = "尚未保存的标题 <script>" };
        using (var visitorDraft = Parse((await renderer.RenderBlockAsync(Link(), Options(draftContent), Ct)).Html.Value))
        {
            Assert.Contains(draftContent.Title, visitorDraft.QuerySelector(".screen-reader-text")!.TextContent, StringComparison.Ordinal);
            Assert.Null(visitorDraft.QuerySelector("script, img"));
        }

        // 只代理聚合入口，读取仍落到真实存储；正文查询与树读取均记为错误路径。
        var counted = DispatchProxy.Create<ICommentStore, CommentStoreProbe>();
        var probe = (CommentStoreProbe)counted;
        probe.Inner = comments;
        var countedRenderer = new CoreBlockRenderer(services.GetRequiredService<IBlockRegistry>(), new CommentServices(services, counted));
        var pair = new BlockTree { Blocks = [Count(), Link()] };
        await countedRenderer.RenderAsync(pair, Options(first), Ct);
        Assert.Equal(1, probe.CountReads);
        Assert.Equal([first.Id], Assert.Single(probe.Batches));
        await countedRenderer.RenderAsync(pair, Options(first), Ct);
        Assert.Equal(2, probe.CountReads);
        var query = new BlockTree { Blocks = [new Block { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { search = "CommentsScene", perPage = 10, sticky = "ignore", orderBy = "title", order = "asc" }), Children = [new Block { Type = "core/post-template", Children = pair.Blocks }] }] };
        using (var loop = Parse((await countedRenderer.RenderAsync(query, cancellationToken: Ct)).Value))
        {
            var rows = loop.QuerySelectorAll(".np-post-template > li");
            Assert.Equal(2, rows.Length);
            Assert.Equal(["1", "0"], rows.Select(static row => row.QuerySelector(".np-post-comments-count")!.TextContent));
            Assert.Equal(["/comments-first#comments", "/comments-second#respond"], rows.Select(static row => row.QuerySelector("a")!.GetAttribute("href")));
            Assert.Contains(first.Title, rows[0].QuerySelector(".screen-reader-text")!.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain(second.Title, rows[0].TextContent, StringComparison.Ordinal);
        }
        Assert.Equal(3, probe.CountReads);
        Assert.Equal([first.Id, second.Id], probe.Batches[2]);
        await countedRenderer.RenderAsync(query, cancellationToken: Ct);
        Assert.Equal(4, probe.CountReads);
        Assert.Equal(0, probe.BodyReads);

        // 页面由真实 HTTP 渲染并缓存；不同请求连接在审核和删除后读取新的数据库代际。
        await AssertHttpAsync(1);
        await AssertHttpAsync(1);
        await comments.SetStatusAsync(pending, CommentStatus.Approved, Ct);
        await AssertHttpAsync(2);
        Assert.True(await comments.DeleteAsync(pending, Ct));
        await AssertHttpAsync(1);

        var closed = first with { CommentsOpen = false };
        Assert.Equal("", (await renderer.RenderBlockAsync(Link(), Options(closed), Ct)).Html.Value);
        using (var count = Parse((await renderer.RenderBlockAsync(Count(), Options(closed), Ct)).Html.Value))
            Assert.Equal("1", count.QuerySelector("div")!.TextContent);
        using (var closedPreview = Parse((await renderer.RenderBlockAsync(Link(), Options(closed, preview: true), Ct)).Html.Value))
            Assert.Equal("/comments-first#comments", closedPreview.QuerySelector(".np-post-comments-link a")!.GetAttribute("href"));
        var unsupported = first with { Type = "commentless" };
        Assert.Equal("", (await renderer.RenderBlockAsync(Link(), Options(unsupported), Ct)).Html.Value);
        Assert.NotEmpty((await renderer.RenderBlockAsync(Link(), Options(unsupported, preview: true), Ct)).Html.Value);

        var published = first.PublishedAt!.Value;
        Assert.False(CommentRules.IsAutoClosed(first, 1, new FixedClock(published.AddDays(1))));
        Assert.True(CommentRules.IsAutoClosed(first, 1, new FixedClock(published.AddDays(1).AddTicks(1))));
        Assert.False(CommentRules.IsAutoClosed(first with { PublishedAt = null }, 1, new FixedClock(published.AddDays(2))));
        Assert.False(CommentRules.IsAutoClosed(first, 0, new FixedClock(published.AddDays(2))));
        Assert.False(CommentRules.IsAutoClosed(first, int.MaxValue, new FixedClock(DateTimeOffset.MaxValue)));
        await settings.SaveDiscussionAsync(new DiscussionSettings { AutoCloseDays = 1 }, Ct);
        factory.Fixture.Clock.Advance(TimeSpan.FromDays(1));
        Assert.NotEmpty((await renderer.RenderBlockAsync(Link(), Options(first), Ct)).Html.Value);
        Assert.True(Assert.Single(await services.GetRequiredService<ContentViewFactory>().CreateAsync([first], Ct)).CommentsOpen);
        Assert.False((await comments.SaveAsync(Draft(first.Id) with { Status = CommentStatus.Pending }, Ct)).Vetoed);
        factory.Fixture.Clock.Advance(TimeSpan.FromTicks(1));
        Assert.Equal("", (await renderer.RenderBlockAsync(Link(), Options(first), Ct)).Html.Value);
        Assert.NotEmpty((await renderer.RenderBlockAsync(Link(), Options(first, preview: true), Ct)).Html.Value);
        Assert.False(Assert.Single(await services.GetRequiredService<ContentViewFactory>().CreateAsync([first], Ct)).CommentsOpen);
        Assert.True((await comments.SaveAsync(Draft(first.Id), Ct)).Vetoed);
        using (var expiredCount = Parse((await renderer.RenderBlockAsync(Count(), Options(first), Ct)).Html.Value))
            Assert.Equal("1", expiredCount.QuerySelector("div")!.TextContent);
        var history = await comments.SaveAsync(Draft(first.Id) with { Imported = true, Status = CommentStatus.Approved, CreatedAt = published }, Ct);
        Assert.False(history.Vetoed, string.Join("；", history.Messages));
        Assert.Equal(published, history.Comment!.CreatedAt);
        await settings.SaveDiscussionAsync(new DiscussionSettings(), Ct);

        // 公共定义和本地化来自真实 API，数字分组只在独立格式化探针中覆写真实聚合结果。
        var siteStore = site.Services.GetRequiredService<SiteStore>();
        var info = (await siteStore.LoadAsync(Ct))!;
        var priorCulture = CultureInfo.CurrentCulture;
        try
        {
            foreach (var locale in new[] { "en-US", "zh-CN" })
            {
                await siteStore.SaveAsync(info.Name, info.PrimaryUrl, locale, info.TimeZone, info.Description, Ct);
                site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(locale);
                var response = await ApiClient.GetAsync(site, "/api/v1/blocks", principals.Admin, cancellationToken: Ct);
                Assert.Equal(200, response.StatusCode);
                var definitions = ApiClient.Json(response).GetProperty("items").EnumerateArray().ToArray();
                var countDefinition = definitions.Single(static item => item.GetProperty("name").GetString() == "core/post-comments-count");
                var linkDefinition = definitions.Single(static item => item.GetProperty("name").GetString() == "core/post-comments-link");
                Assert.Equal(locale == "en-US" ? "Comments Count" : "评论计数", countDefinition.GetProperty("title").GetString());
                Assert.Equal(locale == "en-US" ? "Comments Link" : "评论链接", linkDefinition.GetProperty("title").GetString());
                Assert.Equal(["contentId"], countDefinition.GetProperty("usesContext").EnumerateArray().Select(static value => value.GetString()));
                Assert.Equal(["contentId", "contentType"], linkDefinition.GetProperty("usesContext").EnumerateArray().Select(static value => value.GetString()));
                Assert.True(countDefinition.GetProperty("supports").GetProperty("textColor").GetBoolean());
                Assert.False(linkDefinition.GetProperty("supports").GetProperty("textColor").GetBoolean());
                Assert.True(linkDefinition.GetProperty("supports").GetProperty("backgroundColor").GetBoolean());
                var countControls = countDefinition.GetProperty("supports").GetProperty("defaultControls");
                var linkControls = linkDefinition.GetProperty("supports").GetProperty("defaultControls");
                Assert.Equal(["padding", "margin"], countControls.GetProperty("spacing").EnumerateArray().Select(static value => value.GetString()));
                Assert.Equal(["padding", "margin"], linkControls.GetProperty("spacing").EnumerateArray().Select(static value => value.GetString()));
                Assert.Equal(["color", "style", "width", "radius"], linkControls.GetProperty("border").EnumerateArray().Select(static value => value.GetString()));
                Assert.DoesNotContain(linkDefinition.GetProperty("attributes").EnumerateObject(), static value => value.Name is "gradient" or "customGradient");
                foreach (var number in new[] { 0, 1, 1234 })
                {
                    probe.FormattedCount = number;
                    using var formatted = Parse((await countedRenderer.RenderAsync(pair, Options(first, preview: true), Ct)).Value);
                    Assert.Equal(number.ToString(CultureInfo.InvariantCulture), formatted.QuerySelector(".np-post-comments-count")!.TextContent);
                    var expected = locale == "en-US" ? number == 0 ? "No comments" : number == 1 ? "1 comment" : "1,234 comments"
                        : number == 0 ? "无评论" : number == 1 ? "1 条评论" : "1,234 条评论";
                    Assert.Equal(expected, formatted.QuerySelector("a")!.TextContent);
                    using var visitorFormatted = Parse((await countedRenderer.RenderAsync(pair, Options(first), Ct)).Value);
                    Assert.Equal(number.ToString(CultureInfo.InvariantCulture), visitorFormatted.QuerySelector(".np-post-comments-count")!.TextContent);
                    Assert.Contains(first.Title, visitorFormatted.QuerySelector(".screen-reader-text")!.TextContent, StringComparison.Ordinal);
                    var visible = visitorFormatted.QuerySelector("a")!.ChildNodes.Where(static node => node.NodeType == AngleSharp.Dom.NodeType.Text).Select(static node => node.TextContent);
                    var expectedVisitor = locale == "en-US" ? expected : number == 0 ? "无评论" : "有" + number.ToString("N0", CultureInfo.CurrentCulture) + "条评论";
                    Assert.Equal(expectedVisitor, string.Concat(visible));
                }
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = priorCulture;
        }

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == first.Slug);
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Equal(2, markup.Split(" /-->", StringSplitOptions.None).Length - 1);
        Assert.Contains("<!-- wp:post-comments-count ", markup, StringComparison.Ordinal);
        Assert.Contains("<!-- wp:post-comments-link ", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<div", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("href", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("screen-reader-text", markup, StringComparison.Ordinal);
        Assert.DoesNotContain(first.Title, markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "comments-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "comments-public", Ct))!;
        Assert.Equal(2, restored.Body.Blocks.Count);
        for (var index = 0; index < tree.Blocks.Count; index++)
        {
            Assert.Equal(tree.Blocks[index].Type, restored.Body.Blocks[index].Type);
            foreach (var attr in tree.Blocks[index].Attrs!.Value.EnumerateObject())
                Assert.True(JsonElement.DeepEquals(attr.Value, restored.Body.Blocks[index].Attrs!.Value.GetProperty(attr.Name)), attr.Name);
        }

        async Task<Content> SaveAsync(string title, string slug, BlockTree body)
        {
            var saved = await contents.SaveAsync(new ContentDraft("post") { Title = title, Slug = slug, Body = body, AuthorId = author, Status = ContentStatus.Published, CommentsOpen = true }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return saved.Content!;
        }

        async Task<string> PreviewAsync(Block block, object context)
        {
            var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block, context }, principals.Admin, cancellationToken: Ct);
            Assert.Equal(200, response.StatusCode);
            return ApiClient.Json(response).GetProperty("html").GetString()!;
        }

        async Task AssertHttpAsync(int expected)
        {
            var response = await site.SendAsync("/comments-first", Ct);
            Assert.Equal(200, response.StatusCode);
            using var document = Parse(response.Body);
            Assert.Equal(expected.ToString(CultureInfo.InvariantCulture), Assert.Single(document.QuerySelectorAll(".np-post-comments-count")).TextContent);
            Assert.Equal("/comments-first#comments", Assert.Single(document.QuerySelectorAll(".np-post-comments-link a")).GetAttribute("href"));
            Assert.Contains("有" + expected.ToString(CultureInfo.InvariantCulture) + "条评论", document.QuerySelector(".np-post-comments-link")!.TextContent, StringComparison.Ordinal);
        }
    }

    private static Block Count() => new() { Type = "core/post-comments-count" };
    private static Block Link() => new() { Type = "core/post-comments-link" };
    private static CommentDraft Draft(long id) => new(id) { AuthorName = "访客", AuthorEmail = "comments@example.com", Body = "评论正文" };
    private static BlockRenderOptions Options(Content content, bool preview = false) => new() { Preview = preview, Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = content.Id, [BlockContextKeys.ContentType] = content.Type, [BlockContextKeys.Content] = content } };
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class CommentServices(IServiceProvider services, ICommentStore comments) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(ICommentStore) ? comments
            : serviceType == typeof(IServiceScopeFactory) || serviceType == typeof(IHttpContextAccessor) ? null
            : services.GetService(serviceType);
    }

    /// <summary>保留真实聚合读取并记录次数；格式化场景可单独替换数量。</summary>
    public class CommentStoreProbe : DispatchProxy
    {
        /// <summary>真实评论存储。</summary>
        public ICommentStore Inner { get; set; } = null!;
        /// <summary>聚合读取次数。</summary>
        public int CountReads { get; private set; }
        /// <summary>正文读取次数。</summary>
        public int BodyReads { get; private set; }
        /// <summary>各次读取的文章范围。</summary>
        public List<long[]> Batches { get; } = [];
        /// <summary>独立格式化场景使用的数量。</summary>
        public int? FormattedCount { get; set; }
        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name is nameof(ICommentStore.QueryAsync) or nameof(ICommentStore.TreeAsync))
                BodyReads++;
            var result = targetMethod.Invoke(Inner, args);
            if (targetMethod.Name == nameof(ICommentStore.CountsAsync))
            {
                CountReads++;
                var ids = (IReadOnlyList<long>)args![0]!;
                Batches.Add([.. ids]);
                if (FormattedCount is { } value)
                    return OverrideAsync((Task<IReadOnlyDictionary<long, int>>)result!, ids, value);
            }
            return result;
        }

        private static async Task<IReadOnlyDictionary<long, int>> OverrideAsync(Task<IReadOnlyDictionary<long, int>> read, IReadOnlyList<long> ids, int value)
        {
            await read;
            return ids.ToDictionary(static id => id, _ => value);
        }
    }
}

/// <summary>为读屏标题提供恶意文本，并注册不支持评论的公开内容类型。</summary>
public sealed class PostCommentsScenePlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.Filter(ContentHooks.Title.For("post"), static (title, _) => title + " <img src=x onerror=bad()> & hook", id: "post-comments-title");
        shell.ContentTypes.Add("commentless", static type => type.Label("无评论类型").Supports(ContentFeature.Title | ContentFeature.Body).Public("/commentless/{slug}"));
    }
}
