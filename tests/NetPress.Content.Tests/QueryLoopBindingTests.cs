using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming.Assets;
using NetPress.Users;
using EventsSample = NetPress.Samples.Events.EventsPlugin;

namespace NetPress.Contents.Tests;

/// <summary>
/// 区块上下文、查询循环与绑定（42 第 3 周）。一条场景——首页模板用查询循环列出「新闻」分类最新三篇（标题链接、站点格式的日期、摘要、
/// 受密码保护的不给摘要、特色图、作者）；分类模板「沿用主查询」；活动正文里的段落绑到「地点」字段，改字段前台跟着变（纯文本会编码），
/// 标题绑到内容本身、段落绑到站点名，没登记的数据源与没有的字段保留原值；插件登记的数据源也能用；REST 存取区块树时绑定原样往返。
/// 同站点的独立文章验证日期与标题双向排序、四种置顶语义、分页排除当前文章、草稿过滤与 REST 标题倒序。
/// 同一批文章验证多分类法包含排除、ID 与 slug 并集、后代开关、默认 JSON 字段与旧条件叠加的真实渲染。
/// 同站点继续验证分页存储、独立与继承查询、嵌套与同步样板隔离、导航可访问性，以及缓存父容器下的更新。
/// </summary>
public sealed class QueryLoopBindingTests
{
    private const long TitleFillContentId = long.MaxValue - 42;
    private const string FeaturedImageAttrs = """
        {"isLink":true,"size":"full","linkTarget":"_blank","rel":"opener nofollow","aspectRatio":"4/3","width":"32vw","height":"12rem","scale":"fill","dimRatio":35,"customOverlayColor":"#123456","customGradient":"linear-gradient(90deg,#123456,#abcdef)",
         "border":{"width":"3px","color":"#345678","style":"dashed"},"borderRadius":{"all":"10px"},"shadow":"1px 2px 3px #123456",
         "viewportStyles":{"@mobile":{"border":{"width":"5px","radius":"14px"}}}}
        """;
    private const string Loop = """{"v":1,"blocks":[{"type":"core/query","attrs":{"taxonomy":"category","terms":"news","perPage":3},"children":[{"type":"core/post-template","children":[{"type":"core/post-title","attrs":{"level":3,"isLink":true}},{"type":"core/post-date"},{"type":"core/post-excerpt"},{"type":"core/post-featured-image","attrs": """ + FeaturedImageAttrs + """},{"type":"core/post-author","attrs":{"prefix":"作者："}},{"type":"core/cover","attrs":{"useFeaturedImage":true,"src":"/stale-background.mp4","backgroundType":"video","dimRatio":50},"children":[{"type":"core/paragraph","attrs":{"text":"特色封面正文"}}]}]}]}]}""";

    private const string Inherit = """{"v":1,"blocks":[{"type":"core/query","attrs":{"inherit":true},"children":[{"type":"core/post-template","children":[{"type":"core/post-title"}]}]}]}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 照片查询样板仅为缺少特色图的真实文章显示占位()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var image = Assert.IsType<MediaItem>((await services.GetRequiredService<IMediaLibrary>().UploadAsync(new MediaUpload
        {
            FileName = "sample.png",
            Content = new MemoryStream(ApiClient.Pixel),
            Alt = "有特色图的文章",
        }, Ct)).Item);
        var missing = Assert.IsType<Content>((await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "Photo pattern no image",
            Slug = "photo-pattern-no-image",
            Status = ContentStatus.Published,
        }, Ct)).Content);
        var present = Assert.IsType<Content>((await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "Photo pattern with image",
            Slug = "photo-pattern-with-image",
            Status = ContentStatus.Published,
            FeaturedMediaId = image.Id,
        }, Ct)).Content);
        var tree = BlockTree.Parse("""
            {"v":1,"blocks":[{"type":"core/query","attrs":{"search":"Photo pattern"},"children":[
              {"type":"core/post-template","children":[{"type":"core/post-featured-image","attrs":{"aspectRatio":"1"}}]},
              {"type":"core/query-no-results","children":[{"type":"core/paragraph","attrs":{"text":"No matching posts"}}]}
            ]}]}
            """);
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var parser = new HtmlParser();
        var preview = new BlockRenderOptions
        {
            Preview = true,
            Context = new Dictionary<string, object?> { [BlockContextKeys.PatternThumbnail] = true },
        };

        using var thumbnail = parser.ParseDocument((await renderer.RenderDocumentAsync(tree, preview, Ct)).Html.Value);
        var placeholder = thumbnail.QuerySelector($".post-{missing.Id} .np-post-featured-image__placeholder");
        Assert.NotNull(placeholder);
        Assert.Equal("true", placeholder.GetAttribute("aria-hidden"));
        Assert.Contains("aspect-ratio:1", placeholder.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Equal(image.Alt, thumbnail.QuerySelector($".post-{present.Id} .np-post-featured-image img")?.GetAttribute("alt"));
        Assert.Null(thumbnail.QuerySelector(".np-query-no-results"));

        using var editor = parser.ParseDocument((await renderer.RenderDocumentAsync(tree, new BlockRenderOptions { Preview = true }, Ct)).Html.Value);
        Assert.NotNull(editor.QuerySelector($".post-{missing.Id} .np-post-featured-image:empty"));
        using var visitor = parser.ParseDocument((await renderer.RenderDocumentAsync(tree, preview with { Preview = false }, Ct)).Html.Value);
        Assert.Null(visitor.QuerySelector($".post-{missing.Id} .np-post-featured-image"));

        tree.Blocks[0].Attrs = JsonSerializer.SerializeToElement(new { search = "NoMatchFixture" });
        using var noMatches = parser.ParseDocument((await renderer.RenderDocumentAsync(tree, preview, Ct)).Html.Value);
        Assert.Null(noMatches.QuerySelector(".np-post-template"));
        Assert.Equal("No matching posts", noMatches.QuerySelector(".np-query-no-results p")?.TextContent);
    }

    [Fact]
    public async Task 查询绑定字段的编辑数据仅在有权编辑该行的预览中出现()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsSample)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var binding = BlockTree.Parse("""
            {"v":1,"blocks":[{"type":"core/query","attrs":{"postType":"event","search":"QueryFieldProof"},"children":[
              {"type":"core/post-template","children":[
                {"type":"core/paragraph","attrs":{"text":"原文"},"bindings":{"text":{"source":"core/field","args":{"key":"venue"}}}}
              ]}
            ]}]}
            """);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        async Task<Content> CreateAsync(string slug, string venue, long? authorId, BlockTree? body = null)
        {
            var saved = await store.SaveAsync(new ContentDraft(EventsSample.EventType)
            {
                Title = "QueryFieldProof " + slug,
                Slug = slug,
                Status = ContentStatus.Published,
                AuthorId = authorId,
                Body = body ?? BlockTree.Empty,
                Fields = new Dictionary<string, JsonElement>
                {
                    ["starts_at"] = JsonSerializer.SerializeToElement("2030-05-01T12:00:00Z"),
                    ["venue"] = JsonSerializer.SerializeToElement(venue),
                },
            }, Ct);
            return Assert.IsType<Content>(saved.Content);
        }
        const string ownerVenue = "Owner <draft> \"text\"";
        var own = await CreateAsync("owned-field", ownerVenue, users.Author.GetUserId(), binding);
        var other = await CreateAsync("other-field", "Other venue", users.Admin.GetUserId());

        var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render",
            new { block = binding.Blocks[0], context = new { contentId = own.Id, contentType = EventsSample.EventType } },
            users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        using var document = new HtmlParser().ParseDocument(ApiClient.Json(preview).GetProperty("html").GetString()!);
        var owned = document.QuerySelector($".np-post-template > .post-{own.Id}")!;
        var forbidden = document.QuerySelector($".np-post-template > .post-{other.Id}")!;
        Assert.Equal("venue", owned.GetAttribute("data-np-query-field"));
        Assert.Equal(ownerVenue, owned.GetAttribute("data-np-query-field-value"));
        Assert.Null(owned.QuerySelector("draft"));
        Assert.Contains("Other venue", forbidden.TextContent, StringComparison.Ordinal);
        Assert.Null(forbidden.GetAttribute("data-np-query-field"));

        var guest = (await site.SendAsync("/events/owned-field", Ct)).Body;
        Assert.Contains("Other venue", guest, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-query-field", guest, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 首页查询循环列出分类最新三篇且段落绑到活动地点()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsSample), typeof(WeatherBindingPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var authorId = users.Author.GetUserId()!.Value;

        // —— 步骤：新闻分类下四篇、别的分类一篇；第二篇加密码、第三篇有摘要与特色图 ——
        await using (var scope = site.CreateScope())
        {
            var news = (await scope.ServiceProvider.GetRequiredService<ITermStore>().SaveAsync(new TermDraft("category") { Name = "新闻", Slug = "news" }, Ct)).Term!;
            var cover = (await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().UploadAsync(new MediaUpload { FileName = "cover.png", Content = new MemoryStream(ApiClient.Pixel), Title = "封面", Alt = "封面图" }, Ct)).Item!;
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            for (var day = 1; day <= 4; day++)
            {
                var result = await contents.SaveAsync(new ContentDraft("post")
                {
                    Title = $"新闻{"一二三四"[day - 1]}",
                    Slug = $"news-{day}",
                    Status = ContentStatus.Published,
                    Body = BlockTree.FromText($"新闻{"一二三四"[day - 1]}的正文。"),
                    PublishedAt = new DateTimeOffset(2025, 10, day, 2, 0, 0, TimeSpan.Zero),
                    Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [news.Id] },
                    AuthorId = authorId,
                    Password = day == 2 ? "open-sesame" : null,
                    Excerpt = day == 3 ? "第三篇的摘要" : null,
                    FeaturedMediaId = day == 3 ? cover.Id : null,
                }, Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
            }

            Assert.False((await contents.SaveAsync(new ContentDraft("post") { Title = "杂谈", Slug = "misc", Status = ContentStatus.Published, PublishedAt = new DateTimeOffset(2025, 10, 5, 2, 0, 0, TimeSpan.Zero) }, Ct)).Vetoed);

            var templates = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            Assert.False((await templates.SaveAsync("aurora", "templates/index.liquid", "{% layout 'base' %}{% blocks '" + Loop + "' %}", Ct)).Vetoed);
            Assert.False((await templates.SaveAsync("aurora", "templates/taxonomy-category.liquid", "{% layout 'base' %}{% blocks '" + Inherit + "' %}", Ct)).Vetoed);
        }

        // —— 步骤：首页的查询循环 ——
        var home = (await site.SendAsync("/", Ct)).Body;
        Assert.Single(new HtmlParser().ParseDocument(home).QuerySelectorAll("ul.np-post-template.is-layout-flow"));
        Assert.Contains("<h3 class=\"np-post-title\"><a href=\"/news-4\" target=\"_self\">新闻四</a></h3>", home, StringComparison.Ordinal);
        Assert.True(home.IndexOf("新闻四", StringComparison.Ordinal) < home.IndexOf("新闻三", StringComparison.Ordinal) && home.IndexOf("新闻三", StringComparison.Ordinal) < home.IndexOf("新闻二", StringComparison.Ordinal));
        Assert.DoesNotContain("新闻一", home, StringComparison.Ordinal);   // 只要最新三篇
        Assert.DoesNotContain("杂谈", home, StringComparison.Ordinal);     // 别的分类
        Assert.Contains("新闻四的正文。", home, StringComparison.Ordinal);   // 没写摘要从正文截
        Assert.Contains("第三篇的摘要", home, StringComparison.Ordinal);
        Assert.Contains("无法提供摘要。这是一篇受保护的文章。", home, StringComparison.Ordinal);
        Assert.Equal(3, home.Split("<span class=\"np-post-author__prefix\">作者：</span>").Length - 1);

        // 同一模板里的封面读取每篇文章的特色图；无特色图的兄弟节点保留文字且不串用背景。
        var homeDocument = new HtmlParser().ParseDocument(home);
        var homeDate = homeDocument.QuerySelector(".np-post-date time")!;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(site.Shell.Services.GetRequiredService<ISiteInfo>().Current.TimeZone);
        Assert.Equal(TimeZoneInfo.ConvertTime(new DateTimeOffset(2025, 10, 4, 2, 0, 0, TimeSpan.Zero), zone).ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture), homeDate.GetAttribute("datetime"));
        Assert.Equal("2025年10月4日", homeDate.TextContent);
        var covers = homeDocument.QuerySelectorAll(".np-cover");
        Assert.Equal(3, covers.Length);
        Assert.All(covers, static item => Assert.Equal("特色封面正文", item.QuerySelector(".np-cover__inner p")!.TextContent));
        var coverImage = Assert.Single(homeDocument.QuerySelectorAll(".np-cover > img.np-cover__media"));
        var featuredFigure = Assert.Single(homeDocument.QuerySelectorAll("figure.np-post-featured-image"));
        var featuredImage = Assert.Single(featuredFigure.QuerySelectorAll("img"));
        var featuredOverlay = Assert.Single(featuredFigure.QuerySelectorAll(".np-post-featured-image__overlay"));
        AssertFeaturedImageEffects(featuredImage.GetAttribute("style")!, featuredOverlay.GetAttribute("style")!);
        var viewportClass = Assert.Single(featuredFigure.ClassList, static name => name.StartsWith("np-custom-css-", StringComparison.Ordinal));
        var borderSelector = $".{viewportClass} :is(img,.np-post-featured-image__overlay)";
        Assert.Contains($"@media (width <= 480px){{{borderSelector}{{border-style:solid}}{borderSelector}{{border-width:5px!important;border-radius:14px!important}}}}", home, StringComparison.Ordinal);
        Assert.Equal(featuredImage.GetAttribute("src"), coverImage.GetAttribute("src"));
        Assert.Equal(featuredImage.GetAttribute("src") + " 1w", featuredImage.GetAttribute("srcset"));
        Assert.Equal("auto, (max-width: 1px) 100vw, 1px", featuredImage.GetAttribute("sizes"));
        Assert.Equal("封面图", coverImage.GetAttribute("alt"));
        Assert.Null(homeDocument.QuerySelector(".np-cover video"));
        Assert.DoesNotContain("/stale-background.mp4", home, StringComparison.Ordinal);

        // —— 步骤：独立搜索数据；最旧的 Beta 置顶，日期顺序与标题顺序交错 ——
        const string querySearch = "LoopSortRegression";
        const string alpha = querySearch + " Alpha";
        const string beta = querySearch + " Beta";
        const string gamma = querySearch + " Gamma";
        var queryPostIds = new Dictionary<string, long>(StringComparer.Ordinal);
        Term queryRoot;
        Term queryChild;
        Term queryTag;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            queryRoot = (await terms.SaveAsync(new TermDraft("category") { Name = "循环分类", Slug = "loop-root" }, Ct)).Term!;
            queryChild = (await terms.SaveAsync(new TermDraft("category") { Name = "循环子分类", Slug = "loop-child", ParentId = queryRoot.Id }, Ct)).Term!;
            var other = (await terms.SaveAsync(new TermDraft("category") { Name = "循环其他分类", Slug = "loop-other" }, Ct)).Term!;
            queryTag = (await terms.SaveAsync(new TermDraft("tag") { Name = "循环标签", Slug = "loop-tag" }, Ct)).Term!;
            foreach (var post in new (string Title, string Slug, int Day, string Status, bool Sticky, long Category, long[] Tags)[]
            {
                (alpha, "loop-sort-alpha", 3, ContentStatus.Published, false, queryRoot.Id, []),
                (beta, "loop-sort-beta", 1, ContentStatus.Published, true, queryChild.Id, [queryTag.Id]),
                (gamma, "loop-sort-gamma", 2, ContentStatus.Published, false, other.Id, [queryTag.Id]),
                (querySearch + " Draft", "loop-sort-draft", 4, ContentStatus.Draft, false, queryChild.Id, [queryTag.Id]),
                (querySearch + " StickyDraft", "loop-sort-sticky-draft", 5, ContentStatus.Draft, true, queryChild.Id, [queryTag.Id]),
            })
            {
                var result = await contents.SaveAsync(new ContentDraft("post")
                {
                    Title = post.Title,
                    Slug = post.Slug,
                    Status = post.Status,
                    PublishedAt = new DateTimeOffset(2025, 9, post.Day, 2, 0, 0, TimeSpan.Zero),
                    Sticky = post.Sticky,
                    AuthorId = authorId,
                    Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [post.Category], ["tag"] = post.Tags },
                }, Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
                queryPostIds.Add(post.Title, result.Content!.Id);
            }

            var queryPage = await contents.SaveAsync(new ContentDraft("page")
            {
                Title = querySearch + " Page",
                Status = ContentStatus.Published,
            }, Ct);
            Assert.False(queryPage.Vetoed, string.Join("；", queryPage.Messages));
        }

        // 按完整标题序列断言；普通与置顶草稿均匹配搜索词，管理员预览也只能列已发布的文章。
        foreach (var sort in new (string OrderBy, string Order, string[] Natural, string[] StickyFirst, string[] WithoutSticky)[]
        {
            ("date", "desc", [alpha, gamma, beta], [beta, alpha, gamma], [alpha, gamma]),
            ("date", "asc", [beta, gamma, alpha], [beta, gamma, alpha], [gamma, alpha]),
            ("title", "desc", [gamma, beta, alpha], [beta, gamma, alpha], [gamma, alpha]),
            ("title", "asc", [alpha, beta, gamma], [beta, alpha, gamma], [alpha, gamma]),
        })
        {
            foreach (var mode in new (string? Sticky, string[] Expected)[]
            {
                (null, sort.StickyFirst),
                ("", sort.StickyFirst),
                ("ignore", sort.Natural),
                ("exclude", sort.WithoutSticky),
                ("only", [beta]),
            })
            {
                var titles = await RenderQueryTitlesAsync(new
                {
                    search = querySearch,
                    orderBy = sort.OrderBy,
                    order = sort.Order,
                    sticky = mode.Sticky,
                    perPage = 10,
                });
                Assert.Equal(mode.Expected, titles);
            }
        }

        // REST 渲染会补 schema 默认值：未填方向按标题倒序，未填 sticky 仍优先置顶。
        Assert.Equal([beta, gamma, alpha], await RenderQueryTitlesAsync(new { search = querySearch, orderBy = "title" }));
        Assert.Equal([beta], await RenderQueryTitlesAsync(new { search = querySearch, orderBy = "title", order = "desc", perPage = 1 }));
        // 画布的默认查询读站点条数与指定术语。切回自定义立即用原有条数与筛选。
        await using (var scope = site.CreateScope())
        {
            var options = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
            var reading = await options.ReadingAsync(Ct);
            await options.SaveReadingAsync(reading with { PostsPerPage = 2 }, Ct);
            try
            {
                var savedFilters = new[] { new { taxonomy = "category", ids = new[] { queryChild.Id } } };
                var inherited = new { inherit = true, search = querySearch, perPage = 1, sticky = "ignore", termFilters = savedFilters };
                var custom = new { inherit = false, search = querySearch, perPage = 1, sticky = "ignore", termFilters = savedFilters };
                Assert.Equal([alpha], await RenderQueryTitlesAsync(inherited, templateSlug: "taxonomy-category-" + queryRoot.Slug));
                Assert.Equal([gamma, beta], await RenderQueryTitlesAsync(inherited, templateSlug: "taxonomy-tag-" + queryTag.Slug));
                Assert.Equal([alpha, gamma], await RenderQueryTitlesAsync(inherited, templateSlug: "home"));
                Assert.Equal([beta], await RenderQueryTitlesAsync(custom, templateSlug: "taxonomy-category-" + queryRoot.Slug));
            }
            finally
            {
                await options.SaveReadingAsync(reading, Ct);
            }
        }
        // 先排除当前置顶文章，再跳过 Gamma，最后取一篇 Alpha。
        Assert.Equal([alpha], await RenderQueryTitlesAsync(new
        {
            search = querySearch,
            orderBy = "title",
            order = "desc",
            perPage = 1,
            offset = 1,
            excludeCurrent = true,
        }, queryPostIds[beta]));

        var titleDescending = await ApiClient.GetAsync(site, "/api/v1/content/post?search=" + querySearch + "&order=title_desc", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, titleDescending.StatusCode);
        Assert.Equal([gamma, beta, alpha], ApiClient.Json(titleDescending).GetProperty("items").EnumerateArray().Select(static item => item.GetProperty("title").GetString()));

        // REST 输入直接省略可选 JSON 字段，验证属性反序列化保留 exclude=false、includeChildren=true。
        foreach (var selection in new (object[] Filters, string[] Expected)[]
        {
            ([new { taxonomy = "category", ids = new[] { queryRoot.Id } }], [alpha, beta]),
            ([new { taxonomy = "category", slugs = new[] { queryRoot.Slug } }], [alpha, beta]),
            ([new { taxonomy = "category", ids = new[] { queryRoot.Id }, includeChildren = false }], [alpha]),
            ([new { taxonomy = "category", slugs = new[] { queryRoot.Slug }, includeChildren = false }], [alpha]),
            ([new { taxonomy = "category", ids = new[] { queryRoot.Id }, exclude = true }], [gamma]),
            ([new { taxonomy = "category", slugs = new[] { queryRoot.Slug }, exclude = true, includeChildren = false }], [beta, gamma]),
            ([new { taxonomy = "category", ids = new[] { queryChild.Id }, slugs = new[] { "loop-other" } }], [beta, gamma]),
            ([new { taxonomy = "category", ids = new[] { queryChild.Id }, slugs = new[] { "loop-other" }, exclude = true }], [alpha]),
            ([new { taxonomy = "category", ids = new[] { queryRoot.Id, queryChild.Id }, includeChildren = false }], [alpha, beta]),
            ([new { taxonomy = "category", slugs = new[] { "loop-child", "loop-other" } }], [beta, gamma]),
            ([new { taxonomy = "category", ids = new[] { queryRoot.Id } }, new { taxonomy = "tag", slugs = new[] { queryTag.Slug } }], [beta]),
            ([new { taxonomy = "category", slugs = new[] { queryRoot.Slug } }, new { taxonomy = "tag", ids = new[] { queryTag.Id }, exclude = true }], [alpha]),
            ([new { taxonomy = "category", ids = new[] { queryRoot.Id }, exclude = true }, new { taxonomy = "tag", slugs = new[] { queryTag.Slug } }], [gamma]),
            ([new { taxonomy = "category", ids = new[] { queryRoot.Id } }, new { taxonomy = "category", ids = new[] { queryRoot.Id }, exclude = true }], []),
            ([new { taxonomy = "tag", slugs = new[] { "missing" }, exclude = true }], [alpha, beta, gamma]),
            ([new { taxonomy = "tag", ids = new[] { long.MaxValue }, exclude = true }], [alpha, beta, gamma]),
            ([new { taxonomy = "tag", slugs = new[] { "missing" } }], []),
            ([], [alpha, beta, gamma]),
            ([new { }, new { taxonomy = "category" }, new { taxonomy = "tag", ids = Array.Empty<long>(), slugs = Array.Empty<string>(), exclude = true }], [alpha, beta, gamma]),
            ([new { taxonomy = "category" }, new { taxonomy = "tag", ids = new[] { queryTag.Id } }], [beta, gamma]),
        })
        {
            Assert.Equal(selection.Expected, await RenderQueryTitlesAsync(new
            {
                search = querySearch,
                orderBy = "title",
                order = "asc",
                sticky = "ignore",
                termFilters = selection.Filters,
            }));
        }

        // 切换到未挂接分类法的类型时忽略这些条件，正文仍可保留它们以便切回。
        Assert.Equal([querySearch + " Page"], await RenderQueryTitlesAsync(new
        {
            postType = "page",
            search = querySearch,
            taxonomy = "category",
            terms = queryRoot.Slug,
            termFilters = new object[] { new { taxonomy = "tag", ids = new[] { queryTag.Id } } },
        }));

        // 旧 taxonomy/terms 与新列表继续取交集，空项也保留旧条件的作用。
        foreach (var selection in new (object[] Filters, string[] Expected)[]
        {
            ([new { taxonomy = "tag", ids = new[] { queryTag.Id } }], [beta]),
            ([new { taxonomy = "tag", slugs = new[] { queryTag.Slug }, exclude = true }], [alpha]),
            ([new { taxonomy = "category", slugs = new[] { "loop-other" } }], []),
            ([new { taxonomy = "category", ids = new[] { queryRoot.Id }, exclude = true, includeChildren = false }], [beta]),
            ([], [alpha, beta]),
            ([new { taxonomy = "tag" }], [alpha, beta]),
        })
        {
            Assert.Equal(selection.Expected, await RenderQueryTitlesAsync(new
            {
                search = querySearch,
                orderBy = "title",
                order = "asc",
                sticky = "ignore",
                taxonomy = "category",
                terms = queryRoot.Slug,
                termFilters = selection.Filters,
            }));
        }

        // 分类模板沿用主查询：四篇新闻都在，别的分类不在
        var category = (await site.SendAsync("/category/news", Ct)).Body;
        Assert.All((string[])["新闻一", "密码保护：新闻二", "新闻三", "新闻四"], title => Assert.Contains($"<h2 class=\"np-post-title\">{title}</h2>", category, StringComparison.Ordinal));
        Assert.DoesNotContain("杂谈", category, StringComparison.Ordinal);

        // 编辑器预览：单块预览带上下文就是那一篇
        long postId;
        await using (var scope = site.CreateScope())
        {
            postId = (await scope.ServiceProvider.GetRequiredService<IContentStore>().FindAsync("post", "news-4", Ct))!.Id;
        }

        var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = new { type = "core/post-title" }, context = new { contentId = postId, contentType = "post" } }, users.Author, cancellationToken: Ct);
        using (var previewDocument = new HtmlParser().ParseDocument(ApiClient.Json(preview).GetProperty("html").GetString()!))
        {
            var previewTitle = Assert.Single(previewDocument.QuerySelectorAll("h2.np-post-title"));
            Assert.Equal("新闻四", previewTitle.TextContent);
            Assert.Equal(postId.ToString(System.Globalization.CultureInfo.InvariantCulture), previewTitle.GetAttribute("data-np-post-id"));
            Assert.Equal("post", previewTitle.GetAttribute("data-np-post-type"));
        }
        var excerptPreview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = new { type = "core/post-excerpt", attrs = new { excerptLength = 2 } }, context = new { contentId = postId, contentType = "post" } }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, excerptPreview.StatusCode);
        using (var previewDocument = new HtmlParser().ParseDocument(ApiClient.Json(excerptPreview).GetProperty("html").GetString()!))
        {
            var previewExcerpt = Assert.Single(previewDocument.QuerySelectorAll(".np-post-excerpt"));
            Assert.Equal(postId.ToString(System.Globalization.CultureInfo.InvariantCulture), previewExcerpt.GetAttribute("data-np-post-id"));
            Assert.Equal("post", previewExcerpt.GetAttribute("data-np-post-type"));
            Assert.Equal("新闻四的正文。", previewExcerpt.GetAttribute("data-np-excerpt-source"));
        }
        Assert.DoesNotContain("data-np-post-id", home, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-post-type", home, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-excerpt-source", home, StringComparison.Ordinal);

        // —— 步骤：绑定：经 REST 存一篇活动，正文的段落绑到「地点」字段 ——
        var body = new
        {
            v = 1,
            blocks = new object[]
            {
                new { type = "core/heading", attrs = new { text = "标题占位" }, bindings = new { text = new { source = BlockBindingSources.Content, args = new { key = "title" } } } },
                new { type = "core/paragraph", attrs = new { text = "地点待定" }, bindings = new { text = new { source = BlockBindingSources.Field, args = new { key = "venue" } } } },
                new { type = "core/paragraph", attrs = new { text = "站点名占位" }, bindings = new { text = new { source = BlockBindingSources.Site, args = new { key = "title" } } } },
                new { type = "core/paragraph", attrs = new { text = "天气占位" }, bindings = new { text = new { source = "tests/weather" } } },
                new { type = "core/paragraph", attrs = new { text = "数据源没登记" }, bindings = new { text = new { source = "nope/missing" } } },
                new { type = "core/paragraph", attrs = new { text = "字段没有" }, bindings = new { text = new { source = BlockBindingSources.Field, args = new { key = "missing" } } } },
            },
        };
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/event", new { title = "读书沙龙", slug = "salon", status = "published", body, fields = new Dictionary<string, object> { ["starts_at"] = "2026-03-01T10:00:00Z", ["venue"] = "上海图书馆" } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var eventId = ApiClient.Json(created).GetProperty("id").GetInt64();
        var stored = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/event/{eventId}", users.Admin, cancellationToken: Ct)).GetProperty("body").GetProperty("blocks");
        Assert.Equal("venue", stored[1].GetProperty("bindings").GetProperty("text").GetProperty("args").GetProperty("key").GetString());   // 绑定原样往返

        var siteName = site.Shell.Services.GetRequiredService<ISiteInfo>().Current.Name;
        var salon = (await site.SendAsync("/events/salon", Ct)).Body;
        Assert.Contains(">读书沙龙</h2>", salon, StringComparison.Ordinal);
        Assert.Contains("<p>上海图书馆</p>", salon, StringComparison.Ordinal);
        Assert.DoesNotContain("地点待定", salon, StringComparison.Ordinal);
        Assert.Contains($"<p>{Html.Escape(siteName)}</p>", salon, StringComparison.Ordinal);
        Assert.Contains("<p>晴</p>", salon, StringComparison.Ordinal);
        Assert.Contains("<p>数据源没登记</p>", salon, StringComparison.Ordinal);
        Assert.Contains("<p>字段没有</p>", salon, StringComparison.Ordinal);

        // 改字段，前台跟着变；纯文本字段里的尖括号按文字编码
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var current = (await contents.GetAsync(eventId, Ct))!;
            var fields = new Dictionary<string, JsonElement>(current.Fields, StringComparer.Ordinal) { ["venue"] = JsonSerializer.SerializeToElement("<b>北京</b>") };
            Assert.False((await contents.SaveAsync(current.ToDraft() with { Fields = fields }, Ct)).Vetoed);
        }

        var moved = (await site.SendAsync("/events/salon", Ct)).Body;
        Assert.Contains("<p>&lt;b&gt;北京&lt;/b&gt;</p>", moved, StringComparison.Ordinal);
        Assert.DoesNotContain("上海图书馆", moved, StringComparison.Ordinal);

        Assert.Equal(["重复"], WeatherBindingPlugin.Refused);

        await VerifyNativeQueryExecutionAsync(site, users, (attrs, current) => RenderQueryTitlesAsync(attrs, current));
        await VerifyDatesAsync(site, users.Admin, factory.Fixture.Clock, postId);
        await VerifyPostLeavesAsync(site, users, postId);
        await VerifyPaginationAsync(site, users.Admin);
        await VerifyAuthorNameAsync(site, users, postId);
        await VerifyTitleDisplayAsync(site, users, postId);
        await VerifyPostContentAsync(site, users, postId);
        await VerifyB1MediaAsync(site, users);

        async Task<string[]> RenderQueryTitlesAsync(object attrs, long? currentId = null, string? templateSlug = null)
        {
            var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new
            {
                block = new
                {
                    type = "core/query",
                    attrs,
                    children = new[]
                    {
                        new { type = "core/post-template", children = new[] { new { type = "core/post-title" } } },
                    },
                },
                context = new { contentId = currentId, contentType = "post", templateSlug },
            }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            var html = ApiClient.Json(response).GetProperty("html").GetString()!;
            return XDocument.Parse(html).Descendants("h2").Select(static heading => heading.Value).ToArray();
        }
    }

    /// <summary>同站点集中验证特色图草稿与附加图库的真实查询、身份及变化刷新。</summary>
    private static async Task VerifyB1MediaAsync(TestSite site, TestUsers users)
    {
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        var renderer = scope.ServiceProvider.GetRequiredService<IBlockRenderer>();
        var owner = (await contents.SaveAsync(new ContentDraft("post") { Title = "B1 附加图库", Slug = "b1-attached-gallery", Status = ContentStatus.Published, AuthorId = users.Admin.GetUserId() }, Ct)).Content!;
        var other = (await contents.SaveAsync(new ContentDraft("post") { Title = "B1 其他文章", Slug = "b1-other-media", Status = ContentStatus.Published }, Ct)).Content!;
        var images = new List<MediaItem>();
        foreach (var title in new[] { "Zulu", "Alpha", "Mike" })
        {
            var uploaded = await media.UploadAsync(new MediaUpload { FileName = title + ".png", Content = new MemoryStream(ApiClient.Pixel), Title = title, Alt = title, AttachedTo = owner.Id }, Ct);
            Assert.False(uploaded.Vetoed);
            images.Add(uploaded.Item!);
        }
        var gallery = new Block { Type = "core/gallery", Attrs = JsonSerializer.SerializeToElement(new { dynamicContent = new { source = "core/attached-media", args = new { orderBy = "title", order = "asc" } }, linkTo = "lightbox", navigationButtonType = "both", caption = "实时图库" }) };
        var wrapper = new Block { Type = "core/group", Children = [gallery] };
        Assert.Equal(["Alpha", "Mike", "Zulu"], await TitlesAsync(wrapper, owner));
        var descending = new Block { Type = "core/gallery", Attrs = JsonSerializer.SerializeToElement(new { dynamicContent = new { source = "core/attached-media", args = new { orderBy = "title", order = "desc" } } }) };
        Assert.Equal(["Zulu", "Mike", "Alpha"], await TitlesAsync(descending, owner));
        var newest = new Block { Type = "core/gallery", Attrs = JsonSerializer.SerializeToElement(new { dynamicContent = new { source = "core/attached-media" } }) };
        Assert.Equal(["Mike", "Alpha", "Zulu"], await TitlesAsync(newest, owner));
        // 排序必须先于数据库分页，而非在默认第一页上重新排列。
        var paged = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/media?attachedTo={owner.Id}&orderBy=title&order=asc&pageSize=1&page=2", users.Admin, cancellationToken: Ct));
        Assert.Equal("Mike", Assert.Single(paged.GetProperty("items").EnumerateArray()).GetProperty("title").GetString());
        var added = (await media.UploadAsync(new MediaUpload { FileName = "bravo.png", Content = new MemoryStream(ApiClient.Pixel), Title = "Bravo", Alt = "Bravo", AttachedTo = owner.Id }, Ct)).Item!;
        Assert.Equal(["Alpha", "Bravo", "Mike", "Zulu"], await TitlesAsync(wrapper, owner));
        await media.AttachAsync(images[0].Id, other.Id, Ct);
        Assert.Equal(["Alpha", "Bravo", "Mike"], await TitlesAsync(wrapper, owner));
        Assert.True(await media.DeleteAsync(added.Id, Ct));
        Assert.Equal(["Alpha", "Mike"], await TitlesAsync(wrapper, owner));
        var query = new Block { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { search = other.Title, perPage = 1 }), Children = [new Block { Type = "core/post-template", Children = [gallery] }] };
        using (var loop = await PreviewAsync(query, owner.Id))
        {
            var figure = Assert.Single(loop.QuerySelectorAll(".np-gallery"));
            Assert.Equal(other.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), figure.GetAttribute("data-np-post-id"));
            Assert.Equal("both", figure.GetAttribute("data-np-gallery-nav"));
            Assert.Equal("Zulu", Assert.Single(figure.QuerySelectorAll("img")).GetAttribute("alt"));
        }
        await media.AttachAsync(images[0].Id, null, Ct);
        using (var empty = await PreviewAsync(gallery, other.Id))
        {
            var figure = Assert.Single(empty.QuerySelectorAll(".np-gallery"));
            Assert.Equal(other.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), figure.GetAttribute("data-np-post-id"));
            Assert.Empty(figure.QuerySelectorAll("img"));
        }
        Assert.Equal("", (await renderer.RenderBlockAsync(gallery, new BlockRenderOptions { Context = PostData.ContextFor(other) }, Ct)).Html.Value);

        var featured = new Block { Type = "core/post-featured-image", Attrs = JsonSerializer.Deserialize<JsonElement>(FeaturedImageAttrs) };
        const string draftTitle = "B1 当前草稿 & 特色图";
        using (var preview = await PreviewAsync(featured, owner.Id, new { title = draftTitle, featuredMediaId = images[1].Id }))
        {
            Assert.Equal("Alpha", Assert.Single(preview.QuerySelectorAll("img")).GetAttribute("alt"));
            var link = Assert.Single(preview.QuerySelectorAll("a"));
            Assert.Equal(draftTitle, link.GetAttribute("aria-label"));
            Assert.Equal("_blank", link.GetAttribute("target"));
            Assert.Equal("nofollow noopener", link.GetAttribute("rel"));
            var style = preview.QuerySelector("img")!.GetAttribute("style")!;
            foreach (var declaration in new[] { "aspect-ratio:4/3", "width:32vw", "height:12rem", "object-fit:fill" })
                Assert.Contains(declaration, style, StringComparison.Ordinal);
            var overlay = preview.QuerySelector(".np-post-featured-image__overlay")!.GetAttribute("style")!;
            AssertFeaturedImageEffects(style, overlay);
            Assert.Contains("opacity:0.35", overlay, StringComparison.Ordinal);
            Assert.Contains("background-color:transparent", overlay, StringComparison.Ordinal);
            Assert.Contains("background-image:linear-gradient(90deg,#123456,#abcdef)", overlay, StringComparison.Ordinal);
        }
        using (var cleared = await PreviewAsync(featured, owner.Id, new { featuredMediaId = (long?)null }))
            Assert.Empty(cleared.QuerySelectorAll("img"));
        Assert.Null((await contents.GetAsync(owner.Id, Ct))!.FeaturedMediaId);

        var fallback = new Block { Type = "core/post-featured-image", Attrs = JsonSerializer.SerializeToElement(new { useFirstImageFromPost = true }) };
        var attachmentBody = new BlockTree
        {
            Blocks =
            [
                new Block
                {
                    Type = "core/group",
                    Children = [new Block { Type = "core/image", Attrs = JsonSerializer.SerializeToElement(new { media = images[0].Id, alt = "正文首图" }) }],
                },
                new Block { Type = "core/image", Attrs = JsonSerializer.SerializeToElement(new { media = images[2].Id }) },
            ],
        };
        using (var assigned = await PreviewAsync(fallback, owner.Id, new { body = attachmentBody, featuredMediaId = images[1].Id }))
            Assert.Equal("Alpha", Assert.Single(assigned.QuerySelectorAll("img")).GetAttribute("alt"));
        using (var first = await PreviewAsync(fallback, owner.Id, new { body = attachmentBody, featuredMediaId = (long?)null }))
            Assert.Equal("正文首图", Assert.Single(first.QuerySelectorAll("img")).GetAttribute("alt"));
        using (var disabled = await PreviewAsync(featured, owner.Id, new { body = attachmentBody }))
            Assert.Empty(disabled.QuerySelectorAll("img"));

        foreach (var (position, expectedAlt) in new[] { ("left", "组合媒体首图"), ("right", "组合正文首图") })
        {
            var combinedBody = new BlockTree
            {
                Blocks = [new Block
                {
                    Type = "core/media-text",
                    Attrs = JsonSerializer.SerializeToElement(new
                    {
                        mediaId = images[0].Id, mediaType = "image", mediaPosition = position, mediaAlt = "组合媒体首图",
                    }),
                    Children = [new Block { Type = "core/image", Attrs = JsonSerializer.SerializeToElement(new { media = images[2].Id, alt = "组合正文首图" }) }],
                }],
            };
            using var preview = await PreviewAsync(fallback, owner.Id, new { body = combinedBody });
            Assert.Equal(expectedAlt, Assert.Single(preview.QuerySelectorAll("img")).GetAttribute("alt"));
        }

        var rawBody = new BlockTree
        {
            Blocks = [new Block
            {
                Type = "core/html",
                Attrs = JsonSerializer.SerializeToElement(new
                {
                    html = """<img src="javascript:unsafe()" alt="忽略"><img src="/first.png" alt="HTML 首图" width="80" height="70" onerror="unsafe()"><img src="/second.png">""",
                }),
            }],
        };
        using (var html = await PreviewAsync(fallback, owner.Id, new { body = rawBody }))
        {
            var img = Assert.Single(html.QuerySelectorAll("img"));
            Assert.Equal("/first.png", img.GetAttribute("src"));
            Assert.Equal("HTML 首图", img.GetAttribute("alt"));
            Assert.Equal("80", img.GetAttribute("width"));
            Assert.Equal("70", img.GetAttribute("height"));
            Assert.Null(img.GetAttribute("onerror"));
        }
        var locked = owner with { Body = rawBody, Password = "b1-fallback-locked" };
        Assert.Empty(await TitlesAsync(fallback, locked));
        Assert.Empty(await TitlesAsync(fallback, owner));

        async Task<string[]> TitlesAsync(Block block, Content content)
        {
            var result = await renderer.RenderBlockAsync(block, new BlockRenderOptions { Context = PostData.ContextFor(content) }, Ct);
            using var document = new HtmlParser().ParseDocument(result.Html.Value);
            Assert.DoesNotContain("data-np-post-id", result.Html.Value, StringComparison.Ordinal);
            return document.QuerySelectorAll("img").Select(static image => image.GetAttribute("alt")!).ToArray();
        }
        async Task<AngleSharp.Dom.IDocument> PreviewAsync(Block block, long id, object? draft = null)
        {
            var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block, context = new { contentId = id, contentType = "post", draft } }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return new HtmlParser().ParseDocument(ApiClient.Json(response).GetProperty("html").GetString()!);
        }
    }

    private static void AssertFeaturedImageEffects(string imageStyle, string overlayStyle)
    {
        foreach (var declaration in new[] { "border-color:#345678", "border-style:dashed", "border-width:3px", "border-radius:10px" })
        {
            Assert.Contains(declaration, imageStyle, StringComparison.Ordinal);
            Assert.Contains(declaration, overlayStyle, StringComparison.Ordinal);
        }
        Assert.Contains("box-shadow:1px 2px 3px #123456", imageStyle, StringComparison.Ordinal);
        Assert.DoesNotContain("box-shadow:", overlayStyle, StringComparison.Ordinal);
    }

    /// <summary>同站点贯通标题链接、两种摘要模式与组合作者的动态资料和头像设置。</summary>
    private static async Task VerifyPostLeavesAsync(TestSite site, TestUsers principals, long postId)
    {
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var contents = services.GetRequiredService<IContentStore>();
        var users = services.GetRequiredService<IUserDirectory>();
        var original = (await contents.GetAsync(postId, Ct))!;
        var author = (await users.GetAsync(principals.Author.GetUserId()!.Value, Ct))!;
        var media = services.GetRequiredService<IMediaLibrary>();
        var image = (await media.UploadAsync(new MediaUpload { FileName = "combined-author.png", Content = new MemoryStream(ApiClient.Pixel), Alt = "组合作者头像" }, Ct)).Item!;
        var saved = await users.SaveAsync(author.ToDraft() with { AvatarMediaId = image.Id, Bio = "<strong>动态介绍</strong><script>danger()</script><img src=x onerror=\"danger()\">" }, cancellationToken: Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        author = saved.User!;
        var title = Leaf("post-title", new { level = 0, isLink = true, linkTarget = "_blank", rel = "author & friend", textAlign = "right" });
        using (var document = await RenderAsync(title, original with { Title = "标题 <&>" }))
        {
            var paragraph = Assert.Single(document.QuerySelectorAll("p.np-post-title.has-text-align-right"));
            var link = paragraph.QuerySelector("a")!;
            Assert.Equal("标题 <&>", link.TextContent);
            Assert.Equal("/news-4", link.GetAttribute("href"));
            Assert.Equal("_blank", link.GetAttribute("target"));
            Assert.Equal("author & friend", link.GetAttribute("rel"));
            Assert.Null(paragraph.QuerySelector("script"));
        }
        using (var document = await RenderAsync(Leaf("post-title", new { level = 6, isLink = false, linkTarget = "_blank", rel = "ignored" }), original))
            Assert.Null(Assert.Single(document.QuerySelectorAll("h6.np-post-title")).QuerySelector("a"));

        var emptyTitleContent = original with { Title = "" };
        var emptyTitleOptions = new BlockRenderOptions { Preview = true, Context = PostData.ContextFor(emptyTitleContent) };
        using (var emptyTitle = new HtmlParser().ParseDocument((await renderer.RenderBlockAsync(Leaf("post-title", new { level = 2 }), emptyTitleOptions, Ct)).Html.Value))
        {
            var root = Assert.Single(emptyTitle.QuerySelectorAll("h2.np-post-title"));
            Assert.Equal("", root.TextContent);
            Assert.Equal(original.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), root.GetAttribute("data-np-post-id"));
            Assert.Equal(original.Type, root.GetAttribute("data-np-post-type"));
        }
        using (var emptyTitleVisitor = await RenderAsync(Leaf("post-title", new { level = 2 }), emptyTitleContent))
            Assert.Null(emptyTitleVisitor.QuerySelector(".np-post-title"));

        // 请求语言走真实本地化器；手写和自动摘要均按同一原生规则处理。
        var http = services.GetRequiredService<IHttpContextAccessor>();
        var previous = http.HttpContext;
        try
        {
            foreach (var locale in new[] { "zh-CN", "en-US" })
            {
                http.HttpContext = new DefaultHttpContext();
                http.HttpContext.Features.Set<IRequestCultureFeature>(new RequestCultureFeature(new RequestCulture(locale), null));
                var text = locale == "zh-CN" ? "甲😀乙丙" : "one\ttwo\nthree\r four";
                foreach (var manual in new[] { false, true })
                {
                    var content = original with { Excerpt = manual ? "<strong>" + text + "</strong>" : null, Body = BlockTree.FromText(text) };
                    foreach (var length in new[] { 0, 2, 4, 100 })
                    {
                        foreach (var separate in new[] { false, true })
                        {
                            using var document = await RenderAsync(Leaf("post-excerpt", new { excerptLength = length, moreText = "<em>继续</em><script>danger()</script><img src=x onerror=\"danger()\">", showMoreOnNewLine = separate, textAlign = "center" }), content);
                            var root = document.QuerySelector(".np-post-excerpt.has-text-align-center")!;
                            var paragraph = root.QuerySelector(".np-post-excerpt__excerpt")!;
                            var expected = length == 0 ? "…" : locale == "zh-CN" ? length == 2 ? "甲😀…" : text : length == 2 ? "one two…" : "one two three four";
                            // 行内更多文字属于同段，摘要本身取第一个文本节点。
                            Assert.Equal(expected, paragraph.FirstChild!.TextContent.TrimEnd());
                            Assert.Equal(separate ? 2 : 1, root.QuerySelectorAll("p").Length);
                            var link = root.QuerySelector(".np-post-excerpt__more-link")!;
                            Assert.Equal("继续", link.QuerySelector("em")!.TextContent);
                            Assert.Equal("/news-4", link.GetAttribute("href"));
                            Assert.Null(root.QuerySelector("script, img, [onerror]"));
                        }
                    }
                }
                // 预览初值最多 101 个本地化词或码点，显示长度不影响初值；访客不带私有来源。
                var longText = locale == "zh-CN" ? string.Concat(Enumerable.Repeat("😀", 105)) : string.Join(' ', Enumerable.Range(1, 105).Select(static number => "word" + number));
                var sourceExpected = locale == "zh-CN" ? string.Concat(Enumerable.Repeat("😀", 101)) + "…" : string.Join(' ', Enumerable.Range(1, 101).Select(static number => "word" + number)) + "…";
                foreach (var password in new string?[] { null, "protected" })
                {
                    var content = original with { Excerpt = null, Body = BlockTree.FromText(longText), Password = password };
                    var block = Leaf("post-excerpt", new { excerptLength = 2 });
                    var previewOptions = new BlockRenderOptions { Preview = true, Context = PostData.ContextFor(content) };
                    var result = await renderer.RenderBlockAsync(block, previewOptions, Ct);
                    using var sourceDocument = new HtmlParser().ParseDocument(result.Html.Value);
                    var root = sourceDocument.QuerySelector(".np-post-excerpt")!;
                    Assert.Equal(original.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), root.GetAttribute("data-np-post-id"));
                    Assert.Equal(original.Type, root.GetAttribute("data-np-post-type"));
                    if (password is null)
                    {
                        Assert.Equal(sourceExpected, root.GetAttribute("data-np-excerpt-source"));
                    }
                    else
                    {
                        Assert.DoesNotContain("😀", result.Html.Value, StringComparison.Ordinal);
                        Assert.DoesNotContain("word1", result.Html.Value, StringComparison.Ordinal);
                        Assert.False(string.IsNullOrEmpty(root.GetAttribute("data-np-excerpt-source")));
                    }
                    using var visitor = await RenderAsync(block, content);
                    Assert.Null(visitor.QuerySelector("[data-np-post-id], [data-np-post-type], [data-np-excerpt-source]"));
                }
                using (var empty = await RenderAsync(Leaf("post-excerpt", new { excerptLength = 55, moreText = "继续" }), original with { Excerpt = null, Body = BlockTree.Empty }))
                {
                    Assert.Equal("", empty.QuerySelector(".np-post-excerpt__excerpt")!.TextContent);
                    Assert.Equal("继续", empty.QuerySelector(".np-post-excerpt__more-link")!.TextContent);
                }
                using (var zeroMore = await RenderAsync(Leaf("post-excerpt", new { excerptLength = 55, moreText = "0" }), original))
                    Assert.Null(zeroMore.QuerySelector(".np-post-excerpt__more-link"));
            }
        }
        finally { http.HttpContext = previous; }
        using (var legacy = await RenderAsync(new Block { Type = "core/post-excerpt", Version = 1, Attrs = JsonSerializer.SerializeToElement(new { length = 2 }) }, original with { Excerpt = "旧手写摘要不截断" }))
            Assert.Equal("旧手写摘要不截断", legacy.QuerySelector(".np-post-excerpt__excerpt")!.TextContent);

        var combined = Leaf("post-author", new { showAvatar = true, avatarSize = 64, showBio = true, byline = "<em>撰稿</em><script>danger()</script>", isLink = true, linkTarget = "_blank", textAlign = "center", duotone = new[] { "#123456", "#abcdef" } });
        var rendered = await renderer.RenderBlockAsync(combined, Options(original), Ct);
        using (var document = new HtmlParser().ParseDocument(rendered.Html.Value))
        {
            var root = document.QuerySelector(".np-post-author.has-text-align-center")!;
            Assert.Equal("撰稿", root.QuerySelector(".np-post-author__byline em")!.TextContent);
            Assert.Equal("动态介绍", root.QuerySelector(".np-post-author__bio strong")!.TextContent);
            Assert.Null(root.QuerySelector("script, [onerror]"));
            var link = root.QuerySelector(".np-post-author__name a")!;
            Assert.Equal(author.DisplayName, link.TextContent);
            Assert.Equal("/author/" + author.Slug, link.GetAttribute("href"));
            Assert.Equal("_blank", link.GetAttribute("target"));
            var avatar = root.QuerySelector(".np-post-author__avatar img")!;
            Assert.Equal("64", avatar.GetAttribute("width"));
            Assert.Equal("64", avatar.GetAttribute("height"));
            Assert.Equal(media.UrlFor(image), avatar.GetAttribute("src"));
            Assert.Contains("filter:url(#", avatar.GetAttribute("style"), StringComparison.Ordinal);
            Assert.DoesNotContain("filter:", root.GetAttribute("style") ?? "", StringComparison.Ordinal);
        }
        Assert.Contains("user:" + author.Id, rendered.CacheTags);
        Assert.Contains("media:" + image.Id, rendered.CacheTags);
        Assert.Contains("settings:" + DiscussionSettings.Key, rendered.CacheTags);
        using (var legacy = await RenderAsync(new Block { Type = "core/post-author", Version = 1, Attrs = JsonSerializer.SerializeToElement(new { prefix = "旧署名：" }) }, original))
        {
            Assert.Null(legacy.QuerySelector("img"));
            Assert.Equal("旧署名：", legacy.QuerySelector(".np-post-author__prefix")!.TextContent);
        }
        var settings = services.GetRequiredService<ISiteOptions>();
        var discussion = await settings.DiscussionAsync(Ct);
        try
        {
            await settings.SaveDiscussionAsync(discussion with { ShowAvatars = false }, Ct);
            using var hidden = await RenderAsync(combined, original);
            Assert.Null(hidden.QuerySelector("img"));
            Assert.NotNull(hidden.QuerySelector(".np-post-author__name"));
        }
        finally { await settings.SaveDiscussionAsync(discussion, Ct); }
        using (var restored = await RenderAsync(combined, original))
            Assert.NotNull(restored.QuerySelector("img"));
        using (var hidden = await RenderAsync(Leaf("post-author", new { showAvatar = false, showBio = false, byline = "0", isLink = false }), original))
            Assert.Null(hidden.QuerySelector("img, a, .np-post-author__byline, .np-post-author__bio"));
        using (var other = await RenderAsync(combined, original with { AuthorId = principals.Editor.GetUserId()!.Value }))
            Assert.DoesNotContain("动态介绍", other.Body!.TextContent, StringComparison.Ordinal);
        foreach (var id in new long?[] { null, long.MaxValue })
        {
            using (var missing = await RenderAsync(combined, original with { AuthorId = id }))
                Assert.Null(missing.QuerySelector(".np-post-author"));
        }

        // 无文章作者归档可回退请求作者；显式失效文章不能借此换人。
        var archiveTree = new BlockTree { Blocks = [combined] };
        Assert.False((await services.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/author.liquid", "<main>{% blocks '" + archiveTree.ToJson() + "' %}</main>", Ct)).Vetoed);
        using (var archive = new HtmlParser().ParseDocument((await site.SendAsync("/author/" + author.Slug, Ct)).Body))
            Assert.Equal(author.DisplayName, archive.QuerySelector("main .np-post-author__name")!.TextContent);

        var request = new RequestContext();
        request.SetMain(new RouteValues { Kind = RouteKind.AuthorArchive, Path = "/author/" + author.Slug, Author = author.Slug }, ContentPage.Empty, author: author);
        var archiveRenderer = new CoreBlockRenderer(services.GetRequiredService<IBlockRegistry>(), new LeafServices(services, new Dictionary<Type, object> { [typeof(IRequestContext)] = request }));
        Assert.Contains(author.DisplayName, (await archiveRenderer.RenderBlockAsync(combined, cancellationToken: Ct)).Html.Value, StringComparison.Ordinal);
        var invalidOptions = new BlockRenderOptions { Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = long.MaxValue, [BlockContextKeys.ContentType] = "post" } };
        Assert.Equal("", (await archiveRenderer.RenderBlockAsync(combined, invalidOptions, Ct)).Html.Value);

        // 组合作者和独立头像混排时继续共用查询页的用户、媒体及讨论设置读取范围。
        var countedUsers = System.Reflection.DispatchProxy.Create<IUserDirectory, LeafReadProbe>();
        var userProbe = (LeafReadProbe)countedUsers;
        userProbe.Inner = users;
        var countedMedia = System.Reflection.DispatchProxy.Create<IMediaLibrary, LeafReadProbe>();
        var mediaProbe = (LeafReadProbe)countedMedia;
        mediaProbe.Inner = media;
        var countedSettings = System.Reflection.DispatchProxy.Create<ISiteOptions, LeafReadProbe>();
        var settingsProbe = (LeafReadProbe)countedSettings;
        settingsProbe.Inner = settings;
        var counted = new CoreBlockRenderer(services.GetRequiredService<IBlockRegistry>(), new LeafServices(services, new Dictionary<Type, object> { [typeof(IUserDirectory)] = countedUsers, [typeof(IMediaLibrary)] = countedMedia, [typeof(ISiteOptions)] = countedSettings }));
        var loop = new BlockTree { Blocks = [new Block { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { taxonomy = "category", terms = "news", perPage = 4, sticky = "ignore" }), Children = [new Block { Type = "core/post-template", Children = [combined, Leaf("avatar", new { size = 64 })] }] }] };
        using (var document = new HtmlParser().ParseDocument((await counted.RenderAsync(loop, cancellationToken: Ct)).Value))
        {
            Assert.Equal(4, document.QuerySelectorAll(".np-post-template > li").Length);
            Assert.Equal(8, document.QuerySelectorAll("img").Length);
        }
        Assert.Equal(1, userProbe.Calls.GetValueOrDefault("ForIdsAsync"));
        Assert.Equal(0, userProbe.Calls.GetValueOrDefault("GetAsync"));
        Assert.Equal(1, mediaProbe.Calls.GetValueOrDefault("ForIdsAsync"));
        Assert.Equal(0, mediaProbe.Calls.GetValueOrDefault("GetAsync"));
        Assert.Equal(1, settingsProbe.Calls.GetValueOrDefault("DiscussionAsync"));

        static Block Leaf(string name, object attrs) => new() { Type = "core/" + name, Version = 2, Attrs = JsonSerializer.SerializeToElement(attrs) };
        static BlockRenderOptions Options(Content content) => new() { Context = PostData.ContextFor(content) };
        async Task<AngleSharp.Dom.IDocument> RenderAsync(Block block, Content content) => new HtmlParser().ParseDocument((await renderer.RenderBlockAsync(block, Options(content), Ct)).Html.Value);
    }

    /// <summary>标题装饰先于既有过滤器，预览草稿和访客显示不写回原值。</summary>
    private static async Task VerifyTitleDisplayAsync(TestSite site, TestUsers principals, long postId)
    {
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var original = (await store.GetAsync(postId, Ct))!;
        var http = services.GetRequiredService<IHttpContextAccessor>();
        var previous = http.HttpContext;
        var block = new Block { Type = "core/post-title", Attrs = JsonSerializer.SerializeToElement(new { level = 3, isLink = true }) };
        const string raw = "标题过滤探针";
        const string filtered = " <b>过滤</b> &尾";
        try
        {
            foreach (var locale in new[] { "zh-CN", "en-US" })
            {
                http.HttpContext = new DefaultHttpContext();
                http.HttpContext.Features.Set<IRequestCultureFeature>(new RequestCultureFeature(new RequestCulture(locale), null));
                var protectedTitle = locale == "zh-CN" ? "密码保护：" + raw : "Protected: " + raw;
                var privateTitle = locale == "zh-CN" ? "私密：" + raw : "Private: " + raw;
                foreach (var sample in new[]
                {
                    (Password: (string?)null, Status: ContentStatus.Published, Expected: raw),
                    (Password: "secret", Status: ContentStatus.Published, Expected: protectedTitle),
                    (Password: (string?)null, Status: ContentStatus.Private, Expected: privateTitle),
                    (Password: "secret", Status: ContentStatus.Private, Expected: protectedTitle),
                    (Password: "0", Status: ContentStatus.Published, Expected: raw),
                    (Password: "0", Status: ContentStatus.Private, Expected: privateTitle),
                })
                {
                    var current = original with { Title = raw, Password = sample.Password, Status = sample.Status };
                    foreach (var preview in new[] { false, true })
                    {
                        var result = await renderer.RenderBlockAsync(block, new BlockRenderOptions { Context = PostData.ContextFor(current), Preview = preview }, Ct);
                        using var document = new HtmlParser().ParseDocument(result.Html.Value);
                        var title = Assert.Single(document.QuerySelectorAll("h3.np-post-title a"));
                        Assert.Equal(sample.Expected + filtered, title.TextContent);
                        Assert.Null(title.QuerySelector("b"));
                        Assert.Equal(raw, current.Title);
                        Assert.Contains("content:" + original.Id, result.CacheTags);
                    }
                }
            }
        }
        finally { http.HttpContext = previous; }
        var blank = original with { Id = TitleFillContentId, Title = "", Password = null };
        using (var filled = await RenderAsync(blank, block))
            Assert.Equal("空标题由过滤器填入", filled.QuerySelector("a")!.TextContent);
        var erased = original with { Title = "标题过滤置空", Password = null };
        using (var empty = await RenderAsync(erased, block))
            Assert.Null(empty.QuerySelector("h3"));
        var parent = new Block { Type = "tests/cached-query-wrapper", Children = [block] };
        foreach (var title in new[] { "缓存标题甲", "缓存标题乙", "缓存标题甲" })
        {
            using var document = await RenderAsync(original with { Title = title }, parent);
            Assert.Equal(title, document.QuerySelector("a")!.TextContent);
        }
        var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block, context = new { contentId = original.Id, contentType = "post", draft = new { title = raw } } }, principals.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        using (var document = new HtmlParser().ParseDocument(ApiClient.Json(response).GetProperty("html").GetString()!))
            Assert.Equal(raw + filtered, document.QuerySelector("a")!.TextContent);
        Assert.Equal(original.Title, (await store.GetAsync(postId, Ct))!.Title);

        async Task<AngleSharp.Dom.IDocument> RenderAsync(Content content, Block current) => new HtmlParser().ParseDocument((await renderer.RenderBlockAsync(current, new BlockRenderOptions { Context = PostData.ContextFor(content) }, Ct)).Html.Value);
    }

    /// <summary>同站点验证独立作者名称的动态身份、预览、归档和查询共享读取。</summary>
    private static async Task VerifyAuthorNameAsync(TestSite site, TestUsers principals, long postId)
    {
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var users = services.GetRequiredService<IUserDirectory>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var themeStyles = JsonSerializer.Deserialize<JsonElement>("""{"blocks":{"core/post-author-name":{"color":"#123456","fontSize":"23px"}}}""");
        Assert.Equal(".np-post-author-name{color:#123456;font-size:23px}\n", NetPress.Theming.Liquid.StyleCss.Compile(themeStyles, null));
        var original = (await contents.GetAsync(postId, Ct))!;
        var author = (await users.GetAsync(principals.Author.GetUserId()!.Value, Ct))!;
        var editor = (await users.GetAsync(principals.Editor.GetUserId()!.Value, Ct))!;
        var saved = await users.SaveAsync(author.ToDraft() with { DisplayName = "作者 <script>danger()</script> & 姓名" }, cancellationToken: Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        author = saved.User!;
        var block = new Block { Type = "core/post-author-name", Attrs = JsonSerializer.SerializeToElement(new { isLink = true, linkTarget = "_blank", textAlign = "right", anchor = "dynamic-name", customFontSize = "23px", customTextColor = "#123456", padding = new { top = "11px" }, borderWidth = "2px" }) };
        var options = new BlockRenderOptions { Context = PostData.ContextFor(original) };
        var result = await renderer.RenderBlockAsync(block, options, Ct);
        using (var document = new HtmlParser().ParseDocument(result.Html.Value))
        {
            var root = Assert.Single(document.QuerySelectorAll(".np-post-author-name.has-text-align-right#dynamic-name"));
            var link = Assert.Single(root.QuerySelectorAll("a"));
            Assert.Equal(author.DisplayName, link.TextContent);
            Assert.Equal("/author/" + author.Slug, link.GetAttribute("href"));
            Assert.Equal("_blank", link.GetAttribute("target"));
            Assert.Null(root.QuerySelector("script, img, .np-post-author__bio"));
            Assert.Contains("font-size:23px", root.GetAttribute("style"), StringComparison.Ordinal);
        }
        Assert.Contains("content:" + original.Id, result.CacheTags);
        Assert.Contains("user:" + author.Id, result.CacheTags);
        var cachedParent = new Block { Type = "tests/cached-query-wrapper", Children = [block] };
        foreach (var current in new[] { original, original with { AuthorId = editor.Id }, original })
        {
            using var document = new HtmlParser().ParseDocument((await renderer.RenderBlockAsync(cachedParent, new BlockRenderOptions { Context = PostData.ContextFor(current) }, Ct)).Html.Value);
            Assert.Equal(current.AuthorId == editor.Id ? editor.DisplayName : author.DisplayName, document.QuerySelector(".np-post-author-name a")!.TextContent);
        }
        var plain = new Block { Type = "core/post-author-name" };
        using (var document = new HtmlParser().ParseDocument((await renderer.RenderBlockAsync(plain, options, Ct)).Html.Value))
        {
            Assert.Equal(author.DisplayName, document.QuerySelector(".np-post-author-name")!.TextContent);
            Assert.Null(document.QuerySelector("a"));
        }
        var defaultLink = new Block { Type = "core/post-author-name", Attrs = JsonSerializer.SerializeToElement(new { isLink = true }) };
        using (var document = new HtmlParser().ParseDocument((await renderer.RenderBlockAsync(defaultLink, options, Ct)).Html.Value))
            Assert.Equal("_self", document.QuerySelector("a")!.GetAttribute("target"));

        // REST 预览可覆写草稿作者；保存作者及访客输出不受预览影响。
        foreach (var draftAuthor in new[] { editor.Id, author.Id, editor.Id })
        {
            var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block, context = new { contentId = original.Id, contentType = "post", draft = new { authorId = draftAuthor } } }, principals.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var document = new HtmlParser().ParseDocument(ApiClient.Json(response).GetProperty("html").GetString()!);
            var link = Assert.Single(document.QuerySelectorAll(".np-post-author-name a"));
            Assert.Equal(draftAuthor == editor.Id ? editor.DisplayName : author.DisplayName, link.TextContent);
            Assert.Equal("#author-pseudo-link", link.GetAttribute("href"));
            Assert.False(link.HasAttribute("target"));
        }
        Assert.Equal(original.AuthorId, (await contents.GetAsync(postId, Ct))!.AuthorId);
        Assert.Contains(Html.Escape(author.DisplayName), (await renderer.RenderBlockAsync(plain, options, Ct)).Html.Value, StringComparison.Ordinal);

        // 没有作者或作者已失效时只在预览显示本地化占位。
        var http = services.GetRequiredService<IHttpContextAccessor>();
        var previous = http.HttpContext;
        try
        {
            foreach (var locale in new[] { "zh-CN", "en-US" })
            {
                http.HttpContext = new DefaultHttpContext();
                http.HttpContext.Features.Set<IRequestCultureFeature>(new RequestCultureFeature(new RequestCulture(locale), null));
                foreach (var id in new long?[] { null, long.MaxValue })
                {
                    var missing = PostData.ContextFor(original with { AuthorId = id });
                    Assert.Equal("", (await renderer.RenderBlockAsync(plain, new BlockRenderOptions { Context = missing }, Ct)).Html.Value);
                    using var preview = new HtmlParser().ParseDocument((await renderer.RenderBlockAsync(plain, new BlockRenderOptions { Context = missing, Preview = true }, Ct)).Html.Value);
                    Assert.Equal(locale == "zh-CN" ? "文章作者名称" : "Author Name", preview.QuerySelector(".np-post-author-name")!.TextContent);
                }
                var unsupported = services.GetRequiredService<IContentTypeRegistry>().All.First(static type => !type.Supports.HasFlag(ContentFeature.Author));
                var context = PostData.ContextFor(original with { Type = unsupported.Name });
                Assert.Equal("", (await renderer.RenderBlockAsync(plain, new BlockRenderOptions { Context = context }, Ct)).Html.Value);
                using var notice = new HtmlParser().ParseDocument((await renderer.RenderBlockAsync(plain, new BlockRenderOptions { Context = context, Preview = true }, Ct)).Html.Value);
                Assert.Equal(locale == "zh-CN" ? $"此文章类型（{unsupported.Name}）不支持作者。" : $"This post type ({unsupported.Name}) does not support the author.", notice.QuerySelector(".np-post-author-name")!.TextContent);
            }
        }
        finally { http.HttpContext = previous; }

        var request = new RequestContext();
        request.SetMain(new RouteValues { Kind = RouteKind.AuthorArchive, Path = "/author/" + author.Slug, Author = author.Slug }, ContentPage.Empty, author: author);
        var archiveRenderer = new CoreBlockRenderer(services.GetRequiredService<IBlockRegistry>(), new LeafServices(services, new Dictionary<Type, object> { [typeof(IRequestContext)] = request }));
        using (var archive = new HtmlParser().ParseDocument((await archiveRenderer.RenderBlockAsync(block, cancellationToken: Ct)).Html.Value))
            Assert.Equal(author.DisplayName, archive.QuerySelector("a")!.TextContent);
        var invalid = new BlockRenderOptions { Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = long.MaxValue, [BlockContextKeys.ContentType] = "post" } };
        Assert.Equal("", (await archiveRenderer.RenderBlockAsync(plain, invalid, Ct)).Html.Value);

        // 同页不同作者以及嵌套查询后回到外层，均按文章身份读取，整页只批读一次用户。
        var second = (await contents.SaveAsync(new ContentDraft("post") { Title = "AuthorNameScope B", Slug = "author-name-scope-b", Status = ContentStatus.Published, AuthorId = editor.Id }, Ct)).Content!;
        var first = (await contents.SaveAsync(new ContentDraft("post") { Title = "AuthorNameScope A", Slug = "author-name-scope-a", Status = ContentStatus.Published, AuthorId = author.Id }, Ct)).Content!;
        var countedUsers = DispatchProxy.Create<IUserDirectory, LeafReadProbe>();
        var probe = (LeafReadProbe)countedUsers;
        probe.Inner = users;
        var counted = new CoreBlockRenderer(services.GetRequiredService<IBlockRegistry>(), new LeafServices(services, new Dictionary<Type, object> { [typeof(IUserDirectory)] = countedUsers }));
        var loop = Query("AuthorNameScope", [plain, plain], 2);
        var queryResult = await counted.RenderDocumentAsync(new BlockTree { Blocks = [loop] }, cancellationToken: Ct);
        using (var document = new HtmlParser().ParseDocument(queryResult.Html.Value))
            Assert.Equal(new[] { author.DisplayName, author.DisplayName, editor.DisplayName, editor.DisplayName }, document.QuerySelectorAll(".np-post-author-name").Select(static item => item.TextContent));
        Assert.Equal(1, probe.Calls.GetValueOrDefault("ForIdsAsync"));
        Assert.Equal(0, probe.Calls.GetValueOrDefault("GetAsync"));
        foreach (var id in new[] { author.Id, editor.Id })
            Assert.Contains("user:" + id, queryResult.CacheTags);
        foreach (var id in new[] { first.Id, second.Id })
            Assert.Contains("content:" + id, queryResult.CacheTags);
        var nested = Query(first.Title, [plain, Query(second.Title, [plain], 1), plain], 1);
        using (var document = new HtmlParser().ParseDocument((await renderer.RenderAsync(new BlockTree { Blocks = [nested] }, cancellationToken: Ct)).Value))
            Assert.Equal(new[] { author.DisplayName, editor.DisplayName, author.DisplayName }, document.QuerySelectorAll(".np-post-author-name").Select(static item => item.TextContent));

        static Block Query(string search, IReadOnlyList<Block> children, int count) => new() { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { search, perPage = count, sticky = "ignore", orderBy = "title", order = "asc" }), Children = [new Block { Type = "core/post-template", Children = children }] };
    }

    /// <summary>同站验证动态正文的实体身份、递归、正文入口、权限和公开访客输出。</summary>
    private static async Task VerifyPostContentAsync(TestSite site, TestUsers principals, long postId)
    {
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var original = (await store.GetAsync(postId, Ct))!;
        var leaf = new Block { Type = "core/post-content" };
        var plain = original with { Password = null, Body = BlockTree.FromText("动态正文甲") };
        var parent = new Block { Type = "tests/cached-query-wrapper", Children = [leaf] };
        foreach (var text in new[] { "动态正文甲", "动态正文乙", "动态正文甲" })
        {
            var result = await RenderAsync(parent, plain with { Body = BlockTree.FromText(text) });
            Assert.Contains("<p>" + text + "</p>", result.Html.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("data-np-content-", result.Html.Value, StringComparison.Ordinal);
            Assert.Contains("content:" + original.Id, result.CacheTags);
        }
        foreach (var tag in new[] { "div", "MAIN", "section", "article", "script" })
        {
            var block = new Block { Type = leaf.Type, Attrs = JsonSerializer.SerializeToElement(new { tagName = tag, layout = new { type = "grid", columnCount = 2 }, customFontSize = "23px", padding = new { top = "11px" } }) };
            var body = new BlockTree { Blocks = [new Block { Type = "core/paragraph", Attrs = JsonSerializer.SerializeToElement(new { text = "跨列正文", gridSpan = new { columnSpan = 2 } }) }] };
            var result = await RenderAsync(block, plain with { Body = body });
            using var document = new HtmlParser().ParseDocument(result.Html.Value);
            var root = document.QuerySelector(".np-post-content")!;
            Assert.Equal(tag == "script" ? "DIV" : tag.ToUpperInvariant(), root.TagName);
            Assert.Contains("font-size:23px", root.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains(result.Styles, static style => style.Contains("grid-column:span 2", StringComparison.Ordinal));
        }
        var self = plain with { Body = new BlockTree { Blocks = [BlockTree.Paragraph("递归边界"), leaf] } };
        using (var visitor = new HtmlParser().ParseDocument((await RenderAsync(leaf, self)).Html.Value))
            Assert.Single(visitor.QuerySelectorAll(".np-post-content"));
        Assert.Contains("data-np-content-recursive=\"true\"", (await RenderAsync(leaf, self, true)).Html.Value, StringComparison.Ordinal);
        var rootSelf = await renderer.RenderDocumentAsync(self.Body, new BlockRenderOptions { Context = PostData.ContextFor(self), HookAnchor = BlockHookAnchors.PostContent }, Ct);
        Assert.DoesNotContain("np-post-content", rootSelf.Html.Value, StringComparison.Ordinal);
        var siblings = await renderer.RenderDocumentAsync(new BlockTree { Blocks = [leaf, leaf] }, new BlockRenderOptions { Context = PostData.ContextFor(plain) }, Ct);
        using (var document = new HtmlParser().ParseDocument(siblings.Html.Value))
            Assert.Equal(2, document.QuerySelectorAll(".np-post-content").Length);
        Assert.Equal("", (await renderer.RenderBlockAsync(leaf, cancellationToken: Ct)).Html.Value);
        using (var placeholder = new HtmlParser().ParseDocument((await renderer.RenderBlockAsync(leaf, new BlockRenderOptions { Preview = true }, Ct)).Html.Value))
            Assert.Equal(3, placeholder.QuerySelectorAll(".np-post-content > p").Length);
        Assert.Equal("", (await RenderAsync(leaf, plain with { Body = BlockTree.Empty })).Html.Value);
        Assert.Contains("np-post-content", (await RenderAsync(leaf, plain with { Body = BlockTree.Empty }, true)).Html.Value, StringComparison.Ordinal);

        // 过滤器可填空正文，并能确认转义发生在现有 Body 钩子之前。
        var hooked = plain with { Id = TitleFillContentId, Body = BlockTree.Empty };
        Assert.Contains("正文过滤填空", (await RenderAsync(leaf, hooked)).Html.Value, StringComparison.Ordinal);
        var rawBody = new BlockTree { Blocks = [new Block { Type = "tests/post-content-root-hook", Attrs = JsonSerializer.SerializeToElement(new { raw = "]]>" }) }] };
        Assert.Contains("正文过滤已转义", (await RenderAsync(leaf, hooked with { Body = rawBody })).Html.Value, StringComparison.Ordinal);
        var hookContext = new Dictionary<string, object?>(PostData.ContextFor(plain)) { ["tests/post-content-hooks"] = true };
        var hooks = await renderer.RenderBlockAsync(leaf, new BlockRenderOptions { Context = hookContext }, Ct);
        Assert.Contains("正文根钩子", hooks.Html.Value, StringComparison.Ordinal);

        // API 预览只读取请求草稿，正文存储不被动态叶子改写。
        var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = leaf, context = new { contentId = original.Id, contentType = original.Type, draft = new { body = BlockTree.FromText("请求正文草稿") } } }, principals.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Contains("请求正文草稿", ApiClient.Json(response).GetProperty("html").GetString(), StringComparison.Ordinal);
        Assert.Equal(original.Body.ToJson(), (await store.GetAsync(original.Id, Ct))!.Body.ToJson());

        var a = await SaveAsync("PostContentScope A", "post-content-a", principals.Author.GetUserId()!.Value, BlockTree.FromText("实体正文甲"));
        var b = await SaveAsync("PostContentScope B", "post-content-b", principals.Admin.GetUserId()!.Value, BlockTree.FromText("实体正文乙"));
        var loop = Query("PostContentScope", [leaf], 2);
        using (var document = new HtmlParser().ParseDocument((await renderer.RenderBlockAsync(loop, cancellationToken: Ct)).Html.Value))
            Assert.Equal(new[] { "实体正文甲", "实体正文乙" }, document.QuerySelectorAll(".np-post-content").Select(static item => item.TextContent.Trim()));
        var nested = Query(a.Title, [leaf, Query(b.Title, [leaf], 1), leaf], 1);
        using (var document = new HtmlParser().ParseDocument((await renderer.RenderBlockAsync(nested, cancellationToken: Ct)).Html.Value))
            Assert.Equal(new[] { "实体正文甲", "实体正文乙", "实体正文甲" }, document.QuerySelectorAll(".np-post-content").Select(static item => item.TextContent.Trim()));
        a = (await store.SaveAsync(a.ToDraft() with { Body = new BlockTree { Blocks = [BlockTree.Paragraph("循环甲"), Query(b.Title, [leaf], 1)] } }, Ct)).Content!;
        b = (await store.SaveAsync(b.ToDraft() with { Body = new BlockTree { Blocks = [BlockTree.Paragraph("循环乙"), Query(a.Title, [leaf], 1)] } }, Ct)).Content!;
        var cycle = await RenderAsync(leaf, a);
        Assert.Equal(1, cycle.Html.Value.Split("循环甲", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, cycle.Html.Value.Split("循环乙", StringSplitOptions.None).Length - 1);
        Assert.Contains("data-np-content-recursive=\"true\"", (await RenderAsync(leaf, a, true)).Html.Value, StringComparison.Ordinal);

        var secret = await SaveAsync("PostContentSecret", "post-content-secret", principals.Admin.GetUserId()!.Value, BlockTree.FromText("受保护正文秘密"), "body-secret");
        foreach (var user in new[] { principals.Author, principals.Admin })
        {
            var root = user == principals.Admin ? secret : a;
            var previewBlock = user == principals.Admin ? leaf : Query(secret.Title, [leaf], 1);
            var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = previewBlock, context = new { contentId = root.Id, contentType = "post" } }, user, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
            var html = ApiClient.Json(preview).GetProperty("html").GetString()!;
            if (user == principals.Admin)
                Assert.Contains("受保护正文秘密", html, StringComparison.Ordinal);
            else
                Assert.DoesNotContain("受保护正文秘密", html, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("受保护正文秘密", (await RenderAsync(leaf, secret, true)).Html.Value, StringComparison.Ordinal);
        var ownSecret = await SaveAsync("PostContentOwnSecret", "post-content-own-secret", principals.Author.GetUserId()!.Value, BlockTree.FromText("作者自己的密码正文"), "own-secret");
        var ownPreview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = leaf, context = new { contentId = ownSecret.Id, contentType = "post" } }, principals.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, ownPreview.StatusCode);
        Assert.Contains("作者自己的密码正文", ApiClient.Json(ownPreview).GetProperty("html").GetString(), StringComparison.Ordinal);
        Assert.Contains("data-np-content-editable=\"true\"", ApiClient.Json(ownPreview).GetProperty("html").GetString(), StringComparison.Ordinal);
        var adminQuery = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = Query(secret.Title, [leaf], 1), context = new { contentId = ownSecret.Id, contentType = "post" } }, principals.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, adminQuery.StatusCode);
        Assert.Contains("受保护正文秘密", ApiClient.Json(adminQuery).GetProperty("html").GetString(), StringComparison.Ordinal);
        Assert.Contains("data-np-content-editable=\"false\"", ApiClient.Json(adminQuery).GetProperty("html").GetString(), StringComparison.Ordinal);
        var template = "{% blocks '" + new BlockTree { Blocks = [leaf] }.ToJson() + "' %}";
        Assert.False((await services.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/single-post-" + secret.Slug + ".liquid", template, Ct)).Vetoed);
        foreach (var user in new[] { principals.Author, principals.Admin })
        {
            var locked = await ApiClient.GetAsync(site, "/" + secret.Slug, user, cancellationToken: Ct);
            Assert.Contains("post-password-form", locked.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("受保护正文秘密", locked.Body, StringComparison.Ordinal);
        }
        var anonymous = await ApiClient.GetAsync(site, "/" + secret.Slug, cancellationToken: Ct);
        using (var document = new HtmlParser().ParseDocument(anonymous.Body))
        {
            var token = document.QuerySelector("input[name='__RequestVerificationToken']")!.GetAttribute("value")!;
            foreach (var password in new[] { "wrong", "body-secret" })
            {
                var unlocked = await ApiClient.FormAsync(site, ContentPassword.FormAction, new Dictionary<string, string> { ["password"] = password, ["returnUrl"] = "/" + secret.Slug, ["__RequestVerificationToken"] = token }, ApiClient.Headers(("Cookie", ApiClient.Cookie(anonymous, "np_csrf"))), Ct);
                Assert.Equal(StatusCodes.Status302Found, unlocked.StatusCode);
                var page = await ApiClient.GetAsync(site, "/" + secret.Slug, headers: ApiClient.Headers(("Cookie", ApiClient.Cookie(unlocked, ContentPassword.CookieName))), cancellationToken: Ct);
                Assert.Equal(password == "body-secret", page.Body.Contains("受保护正文秘密", StringComparison.Ordinal));
                Assert.DoesNotContain("data-np-content-", page.Body, StringComparison.Ordinal);
            }
        }

        // 同一个真实模板入口按单篇页码切片；归档查询只展示 more 之前的正文。
        var paged = await SaveAsync("PostContentPaged", "post-content-paged", principals.Admin.GetUserId()!.Value,
            new BlockTree { Blocks = [BlockTree.Paragraph("动态第一页摘要"), new Block { Type = "core/more" }, BlockTree.Paragraph("动态第一页全文"), new Block { Type = "core/nextpage" }, BlockTree.Paragraph("动态第二页")] });
        Assert.False((await services.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/single-post-" + paged.Slug + ".liquid", template, Ct)).Vetoed);
        var firstPage = (await site.SendAsync("/" + paged.Slug, Ct)).Body;
        var secondPage = (await site.SendAsync("/" + paged.Slug + "?page=2", Ct)).Body;
        Assert.Contains("动态第一页全文", firstPage, StringComparison.Ordinal);
        Assert.DoesNotContain("动态第二页", firstPage, StringComparison.Ordinal);
        Assert.Contains("动态第二页", secondPage, StringComparison.Ordinal);
        Assert.DoesNotContain("动态第一页摘要", secondPage, StringComparison.Ordinal);
        Assert.Contains("page-links", secondPage, StringComparison.Ordinal);
        var archiveTree = new BlockTree { Blocks = [Query(paged.Title, [leaf], 1)] };
        Assert.False((await services.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/index.liquid", "{% blocks '" + archiveTree.ToJson() + "' %}", Ct)).Vetoed);
        var archive = (await site.SendAsync("/", Ct)).Body;
        Assert.Contains("动态第一页摘要", archive, StringComparison.Ordinal);
        Assert.Contains("more-link", archive, StringComparison.Ordinal);
        Assert.DoesNotContain("动态第一页全文", archive, StringComparison.Ordinal);
        Assert.DoesNotContain("动态第二页", archive, StringComparison.Ordinal);

        async Task<Content> SaveAsync(string title, string slug, long author, BlockTree body, string? password = null)
        {
            var saved = await store.SaveAsync(new ContentDraft("post") { Title = title, Slug = slug, AuthorId = author, Body = body, Status = ContentStatus.Published, Password = password }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return saved.Content!;
        }
        async Task<BlockRenderResult> RenderAsync(Block block, Content content, bool preview = false) => await renderer.RenderBlockAsync(block, new BlockRenderOptions { Context = PostData.ContextFor(content), Preview = preview }, Ct);
        static Block Query(string search, IReadOnlyList<Block> children, int count) => new() { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { search, perPage = count, sticky = "ignore", orderBy = "title", order = "asc" }), Children = [new Block { Type = "core/post-template", Children = children }] };
    }

    private sealed class LeafServices(IServiceProvider services, IReadOnlyDictionary<Type, object> replacements) : IServiceProvider
    {
        public object? GetService(Type type) => replacements.GetValueOrDefault(type) ?? (type == typeof(IServiceScopeFactory) || type == typeof(IHttpContextAccessor) ? null : services.GetService(type));
    }

    /// <summary>委托真实站点服务，仅计数组合作者共享范围内的资料读取。</summary>
    public class LeafReadProbe : DispatchProxy
    {
        /// <summary>真实站点服务。</summary>
        public object Inner { get; set; } = null!;
        /// <summary>各方法的读取次数。</summary>
        public Dictionary<string, int> Calls { get; } = [];
        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            Calls[targetMethod.Name] = Calls.GetValueOrDefault(targetMethod.Name) + 1;
            return targetMethod.Invoke(Inner, args);
        }
    }

    /// <summary>同站点用简单正文验证原生查询导入后的筛选与站点每页设置。</summary>
    private static async Task VerifyNativeQueryExecutionAsync(TestSite site, TestUsers users, Func<object, long?, Task<string[]>> render)
    {
        const string search = "NativeQueryRuntimeRegression";
        var author = users.Author.GetUserId()!.Value;
        var editor = users.Editor.GetUserId()!.Value;
        var admin = users.Admin.GetUserId()!.Value;
        Content rootA;
        Content rootB;
        Content childA;
        Content childB;
        Content grandchild;
        Content standard;
        Content gallery;
        Content quote;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            rootA = await SaveAsync("page", "A", author);
            rootB = await SaveAsync("page", "B", editor);
            childA = await SaveAsync("page", "C", admin, rootA.Id);
            childB = await SaveAsync("page", "D", author, rootB.Id);
            grandchild = await SaveAsync("page", "E", author, childA.Id);
            standard = await SaveAsync("post", "Standard", author, format: PostFormats.Standard);
            gallery = await SaveAsync("post", "Gallery", editor, format: "gallery");
            quote = await SaveAsync("post", "Quote", admin, format: "quote");
            Assert.False(standard.Terms.ContainsKey(PostFormats.Taxonomy));
            Assert.Single(gallery.Terms[PostFormats.Taxonomy]);

            async Task<Content> SaveAsync(string type, string suffix, long authorId, long? parentId = null, string? format = null)
            {
                var saved = await store.SaveAsync(new ContentDraft(type)
                {
                    Title = search + " " + suffix,
                    Slug = "native-query-runtime-" + suffix.ToLowerInvariant(),
                    Status = ContentStatus.Published,
                    Body = BlockTree.FromText("独立查询样本正文"),
                    AuthorId = authorId,
                    ParentId = parentId,
                    Format = format,
                }, Ct);
                Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
                return saved.Content!;
            }
        }

        // 多作者取并集；旧单作者优先，清空多作者恢复不限制。
        Assert.Equal([rootA.Title, rootB.Title, childB.Title, grandchild.Title], await RenderAsync(new { authors = new[] { author, editor } }));
        Assert.Equal([childA.Title], await RenderAsync(new { author = admin, authors = new[] { author, editor } }));
        Assert.Equal([rootA.Title, rootB.Title, childA.Title, childB.Title, grandchild.Title], await RenderAsync(new { authors = Array.Empty<long>() }));
        // 父内容列表是直接父级的并集，零同时保留根节点，不把孙辈算作命中。
        Assert.Equal([childA.Title, childB.Title], await RenderAsync(new { parents = new[] { rootA.Id, rootB.Id } }));
        Assert.Equal([rootA.Title, rootB.Title, childA.Title], await RenderAsync(new { parents = new[] { 0L, rootA.Id } }));
        Assert.Empty(await RenderAsync(new { parents = new[] { -1L } }));
        // 非层级文章类型忽略父条件；格式 standard 与 gallery 同时命中，quote 留作反例。
        Assert.Equal([gallery.Title, quote.Title, standard.Title], await RenderAsync(new { postType = "post", parents = new[] { rootA.Id } }));
        Assert.Equal([standard.Title], await RenderAsync(new { postType = "post", formats = new[] { "standard" } }));
        Assert.Equal([gallery.Title], await RenderAsync(new { postType = "post", formats = new[] { "gallery" } }));
        Assert.Equal([gallery.Title, standard.Title], await RenderAsync(new { postType = "post", formats = new[] { "standard", "gallery" } }));
        Assert.Equal([standard.Title], await RenderAsync(new { postType = "post", exclude = new[] { gallery.Id }, excludeCurrent = true }, quote.Id));
        Assert.Empty(await RenderAsync(new { postType = "post", exclude = new[] { -1L } }));

        // 原生空每页读取站点设置；旧本站省略值仍为十，显式每页值优先于原生原文。
        await using var settingsScope = site.CreateScope();
        var options = settingsScope.ServiceProvider.GetRequiredService<ISiteOptions>();
        var reading = await options.ReadingAsync(Ct);
        await options.SaveReadingAsync(reading with { PostsPerPage = 2 }, Ct);
        try
        {
            Assert.Equal([rootA.Title, rootB.Title], await RenderAsync(new { perPage = (int?)null, query = new { perPage = (int?)null } }));
            Assert.Equal([rootA.Title, rootB.Title, childA.Title, childB.Title, grandchild.Title], await RenderAsync(new { }));
            Assert.Equal([rootA.Title], await RenderAsync(new { perPage = 1, query = new { perPage = (int?)null } }));
        }
        finally
        {
            await options.SaveReadingAsync(reading, Ct);
        }

        Task<string[]> RenderAsync(object changes, long? currentId = null)
        {
            var attrs = JsonSerializer.SerializeToNode(new { postType = "page", search, orderBy = "title", order = "asc", sticky = "ignore" })!.AsObject();
            foreach (var property in JsonSerializer.SerializeToElement(changes).EnumerateObject())
                attrs[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            return render(attrs, currentId);
        }
    }

    /// <summary>同站点验证日期属性、绑定、秒级修改判断和嵌套查询上下文。</summary>
    private static async Task VerifyDatesAsync(TestSite site, System.Security.Claims.ClaimsPrincipal admin, Microsoft.Extensions.Time.Testing.FakeTimeProvider clock, long postId)
    {
        var info = site.Shell.Services.GetRequiredService<ISiteInfo>().Current;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(info.TimeZone);
        var culture = System.Globalization.CultureInfo.GetCultureInfo(info.Locale);
        const string format = "yyyy-MM-dd HH:mm:ss";
        Content original;
        Content fresh;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            original = (await store.GetAsync(postId, Ct))!;
            var saved = await store.SaveAsync(new ContentDraft("post") { Title = "DateRuntimeRegression", Slug = "date-runtime-regression", Status = ContentStatus.Published }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            fresh = saved.Content!;
        }

        // 显式机器值原样保存；无偏移输入按 UTC 解析后显示站点时间，与参考站一致。
        foreach (var machine in new[] { "2024-03-11T12:13:14+08:00", "2023-11-12T01:02:03", "bad-input" })
        {
            foreach (var bound in new[] { false, true })
            {
                var block = Date(new { datetime = bound ? "占位" : machine, format, isLink = true });
                if (bound)
                    block.Bindings = Binding("tests/date", new { value = machine });
                var document = await RenderAsync(block, postId);
                var time = Assert.Single(document.QuerySelectorAll(".np-post-date a > time"));
                Assert.Equal(machine, time.GetAttribute("datetime"));
                Assert.Equal("/news-4", time.ParentElement!.GetAttribute("href"));
                var expected = DateTimeOffset.TryParse(machine, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
                    ? TimeZoneInfo.ConvertTime(at, zone).ToString(format, culture) : "";
                Assert.Equal(expected, time.TextContent);
            }
        }

        foreach (var block in new[] { Date(new { datetime = "" }), Date(new { datetime = "占位" }, "tests/date", new { value = "" }) })
            Assert.Empty((await RenderAsync(block, postId)).QuerySelectorAll(".np-post-date"));
        // 数据源不提供值时保留显式日期；无需文章上下文也能展示自定义日期，且不产生文章链接。
        var custom = Date(new { datetime = "2023-11-12T01:02:03", format, isLink = true }, "tests/date", new { value = (string?)null });
        var customDocument = await RenderAsync(custom);
        Assert.Equal(TimeZoneInfo.ConvertTime(new DateTimeOffset(2023, 11, 12, 1, 2, 3, TimeSpan.Zero), zone).ToString(format, culture), Assert.Single(customDocument.QuerySelectorAll("time")).TextContent);
        Assert.Empty(customDocument.QuerySelectorAll("a"));
        Assert.Empty((await RenderAsync(Date(new { }))).QuerySelectorAll("time"));

        var relative = Date(new { datetime = clock.GetUtcNow().AddMinutes(2), wpDateFormat = "human-diff" });
        Assert.Equal("2 分 后", Assert.Single((await RenderAsync(relative)).QuerySelectorAll("time")).TextContent);
        relative = Date(new { datetime = clock.GetUtcNow().AddDays(-60), wpDateFormat = "human-diff" });
        Assert.Equal("2 月 前", Assert.Single((await RenderAsync(relative)).QuerySelectorAll("time")).TextContent);

        // 默认显示仍采用站点的 .NET 日期格式，日期绑定参数不能把机器值变成普通文本。
        var dateBinding = Date(new { }, BlockBindingSources.Content, new { key = "date", format = "MM/dd/yyyy" });
        var defaultTime = Assert.Single((await RenderAsync(dateBinding, postId)).QuerySelectorAll("time"));
        Assert.Equal(Machine(original.PublishedAt!.Value), defaultTime.GetAttribute("datetime"));
        Assert.Equal("2025年10月4日", defaultTime.TextContent);
        // 工具栏编辑发布时间只影响本次预览；清空与旧客户端省略字段含义不同。
        var draftDate = original.PublishedAt.Value.AddDays(2);
        var changedDate = await RenderAsync(dateBinding, postId, new { publishedAt = draftDate });
        Assert.Equal(Machine(draftDate), Assert.Single(changedDate.QuerySelectorAll("time")).GetAttribute("datetime"));
        var clearedDate = await RenderAsync(dateBinding, postId, new { publishedAt = (DateTimeOffset?)null });
        Assert.Equal(Machine(original.CreatedAt), Assert.Single(clearedDate.QuerySelectorAll("time")).GetAttribute("datetime"));
        Assert.Equal(Machine(original.PublishedAt.Value), Assert.Single((await RenderAsync(dateBinding, postId)).QuerySelectorAll("time")).GetAttribute("datetime"));
        var paragraph = new Block { Type = "core/paragraph", Bindings = new Dictionary<string, BlockBinding> { ["text"] = new() { Source = BlockBindingSources.Content, Args = JsonSerializer.SerializeToElement(new { key = "date", format = "MM/dd/yyyy" }) } } };
        Assert.Equal("10/04/2025", Assert.Single((await RenderAsync(paragraph, postId)).QuerySelectorAll("p")).TextContent);

        // 新文章发布与修改相等，以及同一秒内保存，均不显示修改日期；下一秒才显示。
        var modified = Date(new { format, isLink = true }, BlockBindingSources.Content, new { key = "modified" });
        var legacyModified = Date(new { displayType = "modified", format, isLink = true });
        foreach (var block in new[] { modified, legacyModified })
            await VerifyHiddenModifiedAsync(block);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        await SaveFreshAsync();
        Assert.True(fresh.UpdatedAt > fresh.PublishedAt!.Value);
        Assert.Equal(fresh.PublishedAt!.Value.ToUnixTimeSeconds(), fresh.UpdatedAt.ToUnixTimeSeconds());
        foreach (var block in new[] { modified, legacyModified })
            await VerifyHiddenModifiedAsync(block);
        clock.Advance(TimeSpan.FromSeconds(1));
        await SaveFreshAsync();
        foreach (var block in new[] { modified, legacyModified })
        {
            var time = Assert.Single((await RenderAsync(block, fresh.Id)).QuerySelectorAll("a > time"));
            Assert.Equal(Machine(fresh.UpdatedAt), time.GetAttribute("datetime"));
            Assert.Equal(TimeZoneInfo.ConvertTime(fresh.UpdatedAt, zone).ToString(format, culture), time.TextContent);
            Assert.Equal("/date-runtime-regression", time.ParentElement!.GetAttribute("href"));
        }

        // 内层查询切换到另一篇文章，回到外层后日期绑定必须恢复外层文章。
        var nested = Query("DateRuntimeRegression", [dateBinding]);
        var outer = Query(original.Title, [dateBinding, nested, dateBinding]);
        var dates = (await RenderAsync(outer, original.Id)).QuerySelectorAll("time");
        Assert.Equal([Machine(original.PublishedAt!.Value), Machine(fresh.PublishedAt!.Value), Machine(original.PublishedAt!.Value)], dates.Select(static time => time.GetAttribute("datetime")));

        // 发布晚于修改时也必须隐藏，不能只检查两个值是否相等。
        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(fresh.ToDraft() with { PublishedAt = fresh.UpdatedAt.AddMinutes(1) }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }
        foreach (var block in new[] { modified, legacyModified })
            await VerifyHiddenModifiedAsync(block);

        string Machine(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);

        async Task VerifyHiddenModifiedAsync(Block block)
        {
            var preview = Assert.Single((await RenderAsync(block, fresh.Id)).QuerySelectorAll("time"));
            Assert.Equal(Machine(fresh.UpdatedAt), preview.GetAttribute("datetime"));
            await using var scope = site.CreateScope();
            var renderer = scope.ServiceProvider.GetRequiredService<IBlockRenderer>();
            var options = new BlockRenderOptions { Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = fresh.Id } };
            Assert.Equal("", (await renderer.RenderBlockAsync(block, options, Ct)).Html.Value);
        }

        async Task SaveFreshAsync()
        {
            await using var scope = site.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(fresh.ToDraft() with { Title = fresh.Title + "!" }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            fresh = saved.Content!;
        }

        async Task<AngleSharp.Dom.IDocument> RenderAsync(Block block, long? contentId = null, object? draft = null)
        {
            var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block, context = contentId.HasValue ? new { contentId, contentType = "post", draft } : null }, admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return new HtmlParser().ParseDocument(ApiClient.Json(response).GetProperty("html").GetString()!);
        }

        static Block Query(string search, IReadOnlyList<Block> children) => new() { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { search, perPage = 1, sticky = "ignore" }), Children = [new Block { Type = "core/post-template", Children = children }] };

        static Dictionary<string, BlockBinding> Binding(string source, object args) => new() { ["datetime"] = new() { Source = source, Args = JsonSerializer.SerializeToElement(args) } };

        static Block Date(object attrs, string? source = null, object? args = null) => new() { Type = "core/post-date", Attrs = JsonSerializer.SerializeToElement(attrs), Bindings = source is null ? null : Binding(source, args!) };
    }

    /// <summary>在同一站点上走完存储分页、前台链接、嵌套与缓存失效。</summary>
    private static async Task VerifyPaginationAsync(TestSite site, System.Security.Claims.ClaimsPrincipal admin)
    {
        const string search = "LoopPaginationRegression";
        var posts = new List<Content>();
        Term category;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            category = (await scope.ServiceProvider.GetRequiredService<ITermStore>().SaveAsync(new TermDraft("category") { Name = "分页回归", Slug = "pagination-regression" }, Ct)).Term!;
            for (var number = 1; number <= 12; number++)
            {
                var saved = await store.SaveAsync(new ContentDraft("post")
                {
                    Title = $"{search} {number:D2}",
                    Slug = $"pagination-{number}",
                    Status = ContentStatus.Published,
                    PublishedAt = new DateTimeOffset(2025, 8, number, 0, 0, 0, TimeSpan.Zero),
                    Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [category.Id] },
                }, Ct);
                Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
                posts.Add(saved.Content!);
            }

            Assert.False((await store.SaveAsync(new ContentDraft("post") { Title = search + " Draft", Status = ContentStatus.Draft }, Ct)).Vetoed);

            // 相同搜索与排序交替命中缓存，仅改变 offset 或排除列表也必须得到各自的结果。
            var query = ContentQuery.For("post").WithStatus(ContentStatus.Published).OrderBy(ContentOrder.TitleAscending).Paged(1, 2) with { Search = search };
            Assert.Equal(0, query.Offset);
            Assert.Empty(query.ExcludeIds);
            var filtered = query with { ExcludeIds = [posts[0].Id, posts[4].Id], Offset = 1 };
            var expected = posts.Where(post => !filtered.ExcludeIds.Contains(post.Id)).Skip(1).Select(static post => post.Id).ToArray();
            var actual = new List<long>();
            for (var number = 1; number <= 5; number++)
            {
                var page = await store.QueryAsync(filtered with { Page = number }, Ct);
                Assert.Equal(9, page.Total);
                Assert.Equal(5, page.TotalPages);
                Assert.Equal(number, page.Page);
                Assert.Equal(number < 5, page.HasNext);
                actual.AddRange(page.Items.Select(static post => post.Id));
            }

            Assert.Equal(expected, actual);
            foreach (var variant in new (ContentQuery Query, long[] Ids, int Total)[]
            {
                (query, [posts[0].Id, posts[1].Id], 12),
                (query with { Offset = 1 }, [posts[1].Id, posts[2].Id], 11),
                (query with { ExcludeIds = [posts[0].Id] }, [posts[1].Id, posts[2].Id], 11),
                (query with { ExcludeIds = [posts[1].Id] }, [posts[0].Id, posts[2].Id], 11),
                (filtered, expected[..2], 9),
                (query with { Offset = -1 }, [posts[0].Id, posts[1].Id], 12),
            })
            {
                var page = await store.QueryAsync(variant.Query, Ct);
                Assert.Equal(variant.Ids, page.Items.Select(static post => post.Id));
                Assert.Equal(variant.Total, page.Total);
            }

            Assert.Equal(posts.Take(2).Select(static post => post.Id), (await store.QueryAsync(query, Ct)).Items.Select(static post => post.Id));
            var overflow = await store.QueryAsync(filtered with { Page = int.MaxValue, PageSize = ContentQuery.MaxPageSize }, Ct);
            Assert.Empty(overflow.Items);
            Assert.Equal(9, overflow.Total);
            Assert.Equal(int.MaxValue, overflow.Page);
            var skippedAll = await store.QueryAsync(query with { Offset = int.MaxValue }, Ct);
            Assert.Empty(skippedAll.Items);
            Assert.Equal(0, skippedAll.Total);
            var largeOffset = await store.QueryAsync(query with { Offset = 101 }, Ct);
            Assert.Empty(largeOffset.Items);
            Assert.Equal(0, largeOffset.Total);
            var counts = await store.CountByStatusAsync(filtered with { Offset = int.MaxValue }, Ct);
            Assert.Equal(10, counts[ContentStatus.Published]);
            Assert.Equal(1, counts[ContentStatus.Draft]);
        }

        // 两个带相同持久 ID 的查询位于缓存容器中，链接从真实输出提取，避免绑定参数拼接实现。
        var left = PaginationQuery(new { search, perPage = 2, offset = 1, orderBy = "title", order = "asc", sticky = "ignore" }, "repeated-query");
        var right = PaginationQuery(new { search, perPage = 1, orderBy = "title", order = "asc", sticky = "ignore" }, "repeated-query");
        var wrapper = new Block { Type = "tests/cached-query-wrapper", Children = [left, right] };
        await SetTemplateAsync("index", wrapper);
        const string note = "\"><script>alert(1)</script>&尾";
        var initialUrl = "/?tag=one&tag=two&note=" + Uri.EscapeDataString(note);
        var first = await ReadAsync(initialUrl);
        var loops = Elements(first, "np-query");
        Assert.Equal(2, loops.Length);
        Assert.Equal(posts.Skip(1).Take(2).Select(static post => post.Title), Titles(loops[0]));
        Assert.Equal([posts[0].Title], Titles(loops[1]));
        Assert.Empty(Elements(first, "np-query-no-results"));
        Assert.Empty(Elements(loops[0], "np-query-pagination-previous"));
        Assert.Equal("1", Assert.Single(loops[0].Descendants(), static element => (string?)element.Attribute("aria-current") == "page").Value);
        var leftNext = Href(loops[0], "np-query-pagination-next");
        var leftParameter = PageParameter(leftNext);
        var rightParameter = PageParameter(Href(loops[1], "np-query-pagination-next"));
        Assert.NotEqual(leftParameter, rightParameter);
        var preserved = QueryHelpers.ParseQuery(new Uri("https://example.test" + leftNext).Query);
        Assert.Equal(["one", "two"], preserved["tag"].ToArray());
        Assert.Equal(note, preserved["note"].ToString());
        Assert.Empty(first.Descendants("script"));
        Assert.Contains("&amp;", first.ToString(SaveOptions.DisableFormatting), StringComparison.Ordinal);
        Assert.Equal("继续", Assert.Single(Elements(loops[0], "np-query-pagination-next")).Attribute("aria-label")?.Value);
        Assert.Equal("→", Assert.Single(Elements(loops[0], "np-query-pagination__arrow")).Value);
        Assert.Equal("true", (string?)Assert.Single(Elements(loops[0], "np-query-pagination__arrow")).Attribute("aria-hidden"));
        Assert.Empty(Elements(loops[0], "screen-reader-text"));

        var second = await ReadAsync(leftNext);
        loops = Elements(second, "np-query");
        Assert.Equal(posts.Skip(3).Take(2).Select(static post => post.Title), Titles(loops[0]));
        Assert.Equal([posts[0].Title], Titles(loops[1]));
        Assert.Equal("返回", Assert.Single(Elements(loops[0], "np-query-pagination-previous")).Attribute("aria-label")?.Value);
        var bothUrl = Href(loops[1], "np-query-pagination-next");
        loops = Elements(await ReadAsync(bothUrl), "np-query");
        Assert.Equal(posts.Skip(3).Take(2).Select(static post => post.Title), Titles(loops[0]));
        Assert.Equal([posts[1].Title], Titles(loops[1]));
        var back = Href(loops[0], "np-query-pagination-previous");
        var backQuery = QueryHelpers.ParseQuery(new Uri("https://example.test" + back).Query);
        Assert.False(backQuery.ContainsKey(leftParameter));
        Assert.Equal("2", backQuery[rightParameter].ToString());
        Assert.Equal(["one", "two"], backQuery["tag"].ToArray());
        Assert.Equal(note, backQuery["note"].ToString());
        Assert.Equal(posts.Skip(1).Take(2).Select(static post => post.Title), Titles(Elements(await ReadAsync(back), "np-query")[0]));

        foreach (var invalid in new[] { "", "0", "-1", "invalid", "2147483648", "2&" + leftParameter + "=3" })
        {
            var page = await ReadAsync(initialUrl + "&" + leftParameter + "=" + invalid);
            Assert.Equal(posts.Skip(1).Take(2).Select(static post => post.Title), Titles(Elements(page, "np-query")[0]));
        }

        var beyond = Elements(await ReadAsync(QueryHelpers.AddQueryString(initialUrl, leftParameter, "2147483647")), "np-query");
        Assert.Empty(Titles(beyond[0]));
        Assert.Single(Elements(beyond[0], "np-query-no-results"));
        Assert.Empty(Elements(beyond[0], "np-query-pagination-next"));
        Assert.Equal("6", QueryHelpers.ParseQuery(new Uri("https://example.test" + Href(beyond[0], "np-query-pagination-previous")).Query)[leftParameter].ToString());
        Assert.Empty(Elements(beyond[1], "np-query-no-results"));

        var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render?" + leftParameter + "=2", new { block = wrapper }, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        var previewRoot = XElement.Parse(ApiClient.Json(preview).GetProperty("html").GetString()!);
        Assert.Equal(posts.Skip(1).Take(2).Select(static post => post.Title), Titles(Elements(previewRoot, "np-query")[0]));
        Assert.All(previewRoot.Descendants("a"), static link => Assert.Equal("#", (string?)link.Attribute("href")));

        // 缓存容器下先更新已查询到的文章，再新增排在最前的文章，均立即反映到结果与总页数。
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            Assert.False((await store.SaveAsync(posts[3].ToDraft() with { Title = posts[3].Title + " updated" }, Ct)).Vetoed);
        }

        Assert.Equal([posts[3].Title + " updated", posts[4].Title], Titles(Elements(await ReadAsync(leftNext), "np-query")[0]));
        await using (var scope = site.CreateScope())
        {
            Assert.False((await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post") { Title = search + " 00", Status = ContentStatus.Published }, Ct)).Vetoed);
        }

        loops = Elements(await ReadAsync(initialUrl), "np-query");
        Assert.Equal([posts[0].Title, posts[1].Title], Titles(loops[0]));
        Assert.Equal([search + " 00"], Titles(loops[1]));
        Assert.Contains(Elements(loops[1], "page-numbers"), static element => element.Value == "13");

        // 旧树没有 ID，两个查询在不同父节点的同一子索引处，完整父路径必须参与隔离。
        var legacy = PaginationQuery(new { search, perPage = 1, orderBy = "title", order = "asc", sticky = "ignore" });
        await SetTemplateAsync("index", new Block { Type = "core/group", Children = [legacy] }, new Block { Type = "core/group", Children = [legacy] });
        loops = Elements(await ReadAsync("/"), "np-query");
        var legacyNext = Href(loops[0], "np-query-pagination-next");
        Assert.NotEqual(PageParameter(legacyNext), PageParameter(Href(loops[1], "np-query-pagination-next")));
        Assert.Equal(legacyNext, Href(Elements(await ReadAsync("/"), "np-query")[0], "np-query-pagination-next"));
        loops = Elements(await ReadAsync(legacyNext), "np-query");
        Assert.Equal([posts[0].Title], Titles(loops[0]));
        Assert.Equal([search + " 00"], Titles(loops[1]));

        // 页码窗口、箭头与标签使用真实 renderer 输出；单页和空查询均没有导航。
        foreach (var window in new (int? Size, string[] Pages)[]
        {
            (null, ["1", "5", "6", "7", "8", "9", "13"]),
            (0, ["1", "7", "13"]),
            (5, ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13"]),
        })
        {
            await SetTemplateAsync("index", PaginationQuery(new { search, perPage = 1 }, midSize: window.Size));
            var next = Href(await ReadAsync("/"), "np-query-pagination-next");
            var middle = await ReadAsync(QueryHelpers.AddQueryString("/", PageParameter(next), "7"));
            var numbers = Assert.Single(Elements(middle, "np-query-pagination-numbers"));
            Assert.Equal(window.Pages, numbers.Elements().Where(static element => element.Value != "…").Select(static element => element.Value));
            Assert.Equal(window.Size == 5 ? 0 : 2, Elements(numbers, "dots").Length);
            Assert.Equal("7", Assert.Single(Elements(numbers, "current")).Value);
            var last = await ReadAsync(QueryHelpers.AddQueryString("/", PageParameter(next), "13"));
            Assert.Empty(Elements(last, "np-query-pagination-next"));
            Assert.Single(Elements(last, "np-query-pagination-previous"));
        }

        foreach (var arrow in new[] { "none", "chevron" })
        {
            await SetTemplateAsync("index", PaginationQuery(new { search, perPage = 1 }, arrow: arrow));
            var page = await ReadAsync("/");
            Assert.Equal(arrow == "none" ? 0 : 1, Elements(page, "np-query-pagination__arrow").Length);
            Assert.Equal(arrow == "none" ? 1 : 0, Elements(page, "np-query-pagination__label").Length);
            if (arrow == "chevron")
            {
                Assert.Equal("»", Assert.Single(Elements(page, "np-query-pagination__arrow")).Value);
                var next = Assert.Single(Elements(page, "np-query-pagination-next"));
                Assert.Equal("继续", next.Attribute("aria-label")?.Value);
                Assert.Equal("»", next.Value);
            }
            else
            {
                var next = Assert.Single(Elements(page, "np-query-pagination-next"));
                Assert.Equal("继续", Assert.Single(next.Descendants("em")).Value);
            }
        }

        await SetTemplateAsync("index", PaginationQuery(new { search, perPage = 100 }), PaginationQuery(new { search = search + " missing" }));
        loops = Elements(await ReadAsync("/"), "np-query");
        Assert.All(loops, static loop => Assert.Empty(Elements(loop, "np-query-pagination")));
        Assert.Empty(Elements(loops[0], "np-query-no-results"));
        Assert.Single(Elements(loops[1], "np-query-no-results"));

        // 页数上限只限制独立查询；零表示无限，乘以每页条数时使用足够大的整数范围。
        await SetTemplateAsync("index", PaginationQuery(new { search, perPage = 2, pages = 0 }));
        var unlimited = await ReadAsync("/");
        var cappedParameter = PageParameter(Href(unlimited, "np-query-pagination-next"));
        Assert.Contains(Elements(unlimited, "page-numbers"), static element => element.Value == "7");
        await SetTemplateAsync("index", PaginationQuery(new { search, perPage = 2, pages = 1 }));
        var capped = await ReadAsync("/");
        Assert.Equal(2, Titles(capped).Length);
        Assert.Empty(Elements(capped, "np-query-pagination"));
        Assert.Empty(Elements(capped, "np-query-no-results"));
        var cappedSecond = await ReadAsync(QueryHelpers.AddQueryString("/", cappedParameter, "2"));
        Assert.Empty(Titles(cappedSecond));
        Assert.Empty(Elements(cappedSecond, "np-query-pagination"));
        Assert.Single(Elements(cappedSecond, "np-query-no-results"));
        foreach (var pages in new[] { 0, int.MaxValue })
        {
            await SetTemplateAsync("index", PaginationQuery(new { search, perPage = 2, pages }));
            var restored = await ReadAsync(QueryHelpers.AddQueryString("/", cappedParameter, "2"));
            Assert.Equal(2, Titles(restored).Length);
            Assert.Single(Elements(restored, "np-query-pagination"));
            Assert.Contains(Elements(restored, "page-numbers"), static element => element.Value == "7");
            Assert.Empty(Elements(restored, "np-query-no-results"));
        }

        await SetTemplateAsync("index", PaginationQuery(new { search, perPage = 2, offset = 101 }));
        var offsetBeyond = await ReadAsync("/");
        Assert.Empty(Titles(offsetBeyond));
        Assert.Empty(Elements(offsetBeyond, "np-query-pagination"));
        Assert.Single(Elements(offsetBeyond, "np-query-no-results"));

        // 原版共享 ID 只联动同组循环，偏移量不会缩短非空页上的原版页码。
        var native = new { inherit = false };
        var shared = PaginationQuery(new { search, perPage = 6, offset = 7, queryId = 7, query = native, enhancedPagination = true }, "native-short");
        var peer = PaginationQuery(new { search, perPage = 1, queryId = 7, query = native, enhancedPagination = true, orderBy = "title", order = "asc" }, "native-peer");
        var other = PaginationQuery(new { search, perPage = 1, queryId = 8, query = native, orderBy = "title", order = "asc" }, "native-other");
        var projected = PaginationQuery(new
        {
            search,
            perPage = 1,
            queryId = 7,
            query = native,
            orderBy = "title",
            order = "asc",
            metadata = new { netpressQuery = new { version = 1 } },
        }, "local-projection");
        await SetTemplateAsync("index", shared, peer, other, projected);
        loops = Elements(await ReadAsync(initialUrl), "np-query");
        Assert.Equal("query-7-page", (string?)loops[0].Attribute("data-np-query-shared"));
        Assert.Equal("query-7-page", (string?)loops[1].Attribute("data-np-query-shared"));
        Assert.Equal("query-8-page", (string?)loops[2].Attribute("data-np-query-shared"));
        Assert.Null(loops[3].Attribute("data-np-query-shared"));
        Assert.Equal(["1", "2", "3"], Elements(loops[0], "page-numbers").Select(static element => element.Value));
        var nativeNext = Href(loops[0], "np-query-pagination-next");
        Assert.Equal("query-7-page", PageParameter(nativeNext));
        var oldKey = Assert.IsType<XAttribute>(loops[1].Attribute("data-np-query-key")).Value;
        Assert.NotEqual("query-7-page", oldKey);
        var legacyWindow = Elements(await ReadAsync(QueryHelpers.AddQueryString(initialUrl, oldKey, "2")), "np-query");
        Assert.Equal(Titles(loops[0]), Titles(legacyWindow[0]));
        Assert.Equal([posts[0].Title], Titles(legacyWindow[1]));
        var sharedPage = Elements(await ReadAsync(QueryHelpers.AddQueryString(nativeNext, oldKey, "3")), "np-query");
        Assert.Empty(Titles(sharedPage[0]));
        Assert.Empty(Elements(sharedPage[0], "np-query-pagination"));
        Assert.Single(Elements(sharedPage[0], "np-query-no-results"));
        Assert.Equal([posts[0].Title], Titles(sharedPage[1]));
        Assert.Equal(Titles(loops[2]), Titles(sharedPage[2]));
        Assert.Equal(Titles(loops[3]), Titles(sharedPage[3]));

        // 嵌套查询覆盖父结果，空子查询也只控制自己的 no-results；返回外层后仍保留外层文章。
        var outer = PaginationQuery(new { search = posts[0].Title, perPage = 1 });
        outer.Children[0].Children =
        [
            new Block { Type = "core/post-title" },
            PaginationQuery(new { search = posts[1].Title }),
            PaginationQuery(new { search = search + " missing" }),
            new Block { Type = "core/post-title" },
        ];
        await SetTemplateAsync("index", outer);
        var nested = await ReadAsync("/");
        Assert.Equal([posts[0].Title, posts[1].Title, posts[0].Title], Titles(nested));
        loops = Elements(nested, "np-query");
        Assert.Empty(Elements(loops[1], "np-query-no-results"));
        Assert.Single(Elements(loops[2], "np-query-no-results"));

        // 同一同步样板在缓存父节点中引用两次，内部 blockId 相同也各有分页状态。
        Content pattern;
        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft(PatternContent.Type)
            {
                Title = "分页同步样板",
                Status = ContentStatus.Published,
                Body = new BlockTree { Blocks = [PaginationQuery(new { search, perPage = 1, orderBy = "title", order = "asc", sticky = "ignore" }, "pattern-query")] },
            }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            pattern = saved.Content!;
        }

        var reference = new Block { Type = PatternContent.RefBlock, Attrs = JsonSerializer.SerializeToElement(new { @ref = pattern.Id }) };
        await SetTemplateAsync("index", new Block { Type = "tests/cached-query-wrapper", Children = [reference, reference] });
        loops = Elements(await ReadAsync("/"), "np-query");
        var patternNext = Href(loops[0], "np-query-pagination-next");
        Assert.NotEqual(PageParameter(patternNext), PageParameter(Href(loops[1], "np-query-pagination-next")));
        loops = Elements(await ReadAsync(patternNext), "np-query");
        Assert.Equal([posts[0].Title], Titles(loops[0]));
        Assert.Equal([search + " 00"], Titles(loops[1]));
        await using (var scope = site.CreateScope())
        {
            Assert.False((await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(pattern.ToDraft() with { Body = BlockTree.FromText("样板已更新") }, Ct)).Vetoed);
        }

        Assert.Equal(["样板已更新", "样板已更新"], (await ReadAsync(patternNext)).Descendants("p").Select(static element => element.Value));

        // 继承真实分类与搜索主查询，沿路由翻页，保留额外的多值查询串。
        await SetTemplateAsync("taxonomy-category", PaginationQuery(new { inherit = true, search = "不应使用", perPage = 1, pages = 1 }));
        await SetTemplateAsync("search", PaginationQuery(new { inherit = true, search = "不应使用", perPage = 1, pages = 1 }));
        foreach (var path in new[] { "/category/" + category.Slug, "/search?q=" + search })
        {
            var start = QueryHelpers.AddQueryString(path, "keep", "a") + "&keep=b";
            var page = await ReadAsync(start);
            Assert.Equal(10, Titles(page).Length);
            var next = Href(page, "np-query-pagination-next");
            Assert.Contains("/page/2?", next, StringComparison.Ordinal);
            Assert.Equal(["a", "b"], QueryHelpers.ParseQuery(new Uri("https://example.test" + next).Query)["keep"].ToArray());
            var last = await ReadAsync(next);
            Assert.Empty(Elements(last, "np-query-pagination-next"));
            var previous = Href(last, "np-query-pagination-previous");
            Assert.DoesNotContain("/page/", previous, StringComparison.Ordinal);
            Assert.Equal(Titles(page), Titles(await ReadAsync(previous)));
            Assert.Empty(Titles(page).Intersect(Titles(last), StringComparer.Ordinal));
            Assert.Equal(path.StartsWith("/search", StringComparison.Ordinal) ? 13 : 12, Titles(page).Length + Titles(last).Length);
            if (path.StartsWith("/search", StringComparison.Ordinal))
            {
                Assert.Equal(search, QueryHelpers.ParseQuery(new Uri("https://example.test" + next).Query)["q"].ToString());
                var plainSearch = QueryHelpers.AddQueryString("/", "s", search) + "&paged=2&keep=a&keep=b";
                var plainSecond = await ReadAsync(plainSearch);
                Assert.Equal(Titles(last), Titles(plainSecond));
                var plainPrevious = Href(plainSecond, "np-query-pagination-previous");
                var query = QueryHelpers.ParseQuery(new Uri("https://example.test" + plainPrevious).Query);
                Assert.Equal(search, query["q"].ToString());
                Assert.Equal(["a", "b"], query["keep"].ToArray());
                Assert.False(query.ContainsKey("s"));
                Assert.False(query.ContainsKey("paged"));
                Assert.Equal(Titles(page), Titles(await ReadAsync(plainPrevious)));
            }
        }

        // 单篇与静态首页继承全局主查询；正文分页不应变成查询分页，独立循环仍可自行翻页。
        Content singularPage;
        ReadingSettings previousReading;
        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("page")
            {
                Title = "单篇主查询继承宿主",
                Slug = "pagination-inherited-page",
                Status = ContentStatus.Published,
                Body = new BlockTree { Blocks = [BlockTree.Paragraph("宿主第一页"), new Block { Type = "core/nextpage" }, BlockTree.Paragraph("宿主第二页")] },
            }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            singularPage = saved.Content!;
            previousReading = await scope.ServiceProvider.GetRequiredService<ISiteOptions>().ReadingAsync(Ct);
        }

        var singularInherited = PaginationQuery(new { inherit = true, search = "不应命中", postType = "post", perPage = 100, pages = 1, offset = 999 }, "singular-inherited");
        var singularSibling = PaginationQuery(new { search, perPage = 2, orderBy = "title", order = "asc", sticky = "ignore" }, "singular-sibling");
        var singularOuter = PaginationQuery(new { search = posts[0].Title, perPage = 1 }, "singular-outer");
        singularOuter.Children[0].Children =
        [
            new Block { Type = "core/post-title" },
            PaginationQuery(new { inherit = true, search = "不应命中", perPage = 100, pages = 1 }, "singular-nested-inherited"),
            new Block { Type = "core/post-title" },
        ];
        await using (var scope = site.CreateScope())
        {
            var tree = new BlockTree
            {
                Blocks = [singularInherited, singularSibling, singularOuter,
                PaginationQuery(new { inherit = true, search = "不应命中", perPage = 100, pages = 1 }, "singular-after"), new Block { Type = "core/post-title" }]
            };
            var template = "<main>{% blocks '" + tree.ToJson() + "' %}<section class=\"singular-body\">{{ content.body }}</section></main>";
            var saved = await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/single-page-" + singularPage.Slug + ".liquid", template, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }
        try
        {
            foreach (var staticHome in new[] { false, true })
            {
                if (staticHome)
                {
                    await using var scope = site.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveReadingAsync(previousReading with { FrontPage = FrontPageMode.Page, FrontPageId = singularPage.Id }, Ct);
                }

                var path = staticHome ? "/" : "/" + singularPage.Slug;
                var singularFirst = await ReadAsync(path);
                var singularLoops = Elements(singularFirst, "np-query");
                Assert.Equal(5, singularLoops.Length);
                var siblingNext = Href(singularLoops[1], "np-query-pagination-next");
                var siblingParameter = PageParameter(siblingNext);
                var inheritedParameter = siblingParameter.Replace("singular-sibling-1-page", "singular-inherited-0-page", StringComparison.Ordinal);
                Assert.NotEqual(siblingParameter, inheritedParameter);
                // 循环页码与正文页码并存，只有独立兄弟查询受自己的页码影响。
                var secondPath = QueryHelpers.AddQueryString(siblingNext, "page", "2");
                secondPath = QueryHelpers.AddQueryString(secondPath, inheritedParameter, "99");
                foreach (var (html, secondPage) in new[] { (singularFirst, false), (await ReadAsync(secondPath), true) })
                {
                    singularLoops = Elements(html, "np-query");
                    foreach (var index in new[] { 0, 3, 4 })
                    {
                        Assert.Equal([singularPage.Title], Titles(singularLoops[index]));
                        Assert.Empty(Elements(singularLoops[index], "np-query-pagination"));
                        Assert.Empty(Elements(singularLoops[index], "np-query-no-results"));
                    }

                    Assert.Equal(secondPage ? [posts[1].Title, posts[2].Title] : new[] { search + " 00", posts[0].Title }, Titles(singularLoops[1]));
                    Assert.Single(Elements(singularLoops[1], "np-query-pagination"));
                    Assert.Equal([posts[0].Title, singularPage.Title, posts[0].Title], Titles(singularLoops[2]));
                    Assert.Empty(Elements(singularLoops[2], "np-query-pagination"));
                    Assert.Equal(singularPage.Title, Titles(html)[^1]);
                    var body = Assert.Single(Elements(html, "singular-body"));
                    Assert.Equal(secondPage ? "宿主第二页" : "宿主第一页", Assert.Single(body.Elements("p")).Value);
                    Assert.Single(Elements(body, "page-links"));
                }
            }
        }
        finally
        {
            await using var scope = site.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveReadingAsync(previousReading, Ct);
        }

        // 已解析的真实 404 主查询为空；不能退回作者的独立筛选而列出文章。
        await SetTemplateAsync("404", PaginationQuery(new { inherit = true, search, perPage = 1 }, "missing-inherited"));
        var missing = await site.SendAsync("/pagination-inheritance-missing", Ct);
        Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);
        var missingLoop = Assert.Single(Elements(XElement.Parse(missing.Body), "np-query"));
        Assert.Empty(Titles(missingLoop));
        Assert.Empty(Elements(missingLoop, "np-post-template"));
        Assert.Empty(Elements(missingLoop, "np-query-pagination"));
        Assert.Single(Elements(missingLoop, "np-query-no-results"));

        var inheritedPreview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new
        {
            block = PaginationQuery(new { inherit = true, search, perPage = 2, orderBy = "title", order = "asc", sticky = "ignore" }),
        }, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, inheritedPreview.StatusCode);
        var inheritedPreviewRoot = XElement.Parse(ApiClient.Json(inheritedPreview).GetProperty("html").GetString()!);
        Assert.Equal([search + " 00", posts[0].Title], Titles(inheritedPreviewRoot));
        Assert.All(inheritedPreviewRoot.Descendants("a"), static link => Assert.Equal("#", (string?)link.Attribute("href")));

        var router = site.Services.GetRequiredService<IPermalinkRouter>();
        foreach (var route in new (RouteValues Values, string First, string Second)[]
        {
            (new() { Kind = RouteKind.FrontPage, Path = "/" }, "/", "/page/2"),
            (new() { Kind = RouteKind.Archive, Path = "/events", Types = ["event"] }, "/events", "/events/page/2"),
            (new() { Kind = RouteKind.Archive, Path = "/blog", PostsPage = true, Slug = "blog" }, "/blog", "/blog/page/2"),
            (new() { Kind = RouteKind.TermArchive, Path = "/category/news", Taxonomy = "category", Term = "news" }, "/category/news", "/category/news/page/2"),
            (new() { Kind = RouteKind.AuthorArchive, Path = "/author/alice", Author = "alice" }, "/author/alice", "/author/alice/page/2"),
            (new() { Kind = RouteKind.DateArchive, Path = "/2025/08/01", Year = 2025, Month = 8, Day = 1 }, "/2025/08/01", "/2025/08/01/page/2"),
            (new() { Kind = RouteKind.Search, Path = "/search", Search = "A&B 空" }, "/search?q=A%26B%20%E7%A9%BA", "/search/page/2?q=A%26B%20%E7%A9%BA"),
        })
        {
            Assert.Equal(route.First, router.PageFor(route.Values, 1));
            Assert.Equal(route.Second, router.PageFor(route.Values, 2));
        }

        // 同一个分页站点验证七类块的作者能力；开发检查不承担公共迁移验收。
        await VerifyQueryAuthoringAsync(site, admin, search);

        async Task SetTemplateAsync(string name, params Block[] blocks)
        {
            await using var scope = site.CreateScope();
            var template = "<main>{% blocks '" + new BlockTree { Blocks = blocks }.ToJson() + "' %}</main>";
            var saved = await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/" + name + ".liquid", template, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        async Task<XElement> ReadAsync(string path)
        {
            var response = await site.SendAsync(path, Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return XElement.Parse(response.Body);
        }
    }

    /// <summary>复用分页样本，检查共享能力、真实样式目标、默认布局与作者树往返。</summary>
    private static async Task VerifyQueryAuthoringAsync(TestSite site, System.Security.Claims.ClaimsPrincipal admin, string search)
    {
        string[] types = ["query", "post-template", "query-pagination", "query-pagination-previous", "query-pagination-numbers", "query-pagination-next", "query-no-results"];
        var definitionsResponse = await ApiClient.GetAsync(site, "/api/v1/blocks", admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, definitionsResponse.StatusCode);
        var definitions = ApiClient.Json(definitionsResponse).GetProperty("items");
        foreach (var type in types)
        {
            var definition = Assert.Single(definitions.EnumerateArray(), item => item.GetProperty("name").GetString() == "core/" + type);
            var supports = definition.GetProperty("supports");
            foreach (var flag in new[] { "fontSize", "fontFamily", "fontWeight", "fontStyle", "lineHeight", "letterSpacing", "textDecoration", "textTransform", "backgroundColor", "gradients" })
                Assert.Equal(type != "query", supports.GetProperty(flag).GetBoolean());
            Assert.Equal(type is "query" or "post-template" ? new[] { "wide", "full" } : type is "query-pagination" or "query-no-results" ? new[] { "left", "center", "right", "wide", "full" } : [], supports.GetProperty("align").EnumerateArray().Select(static item => item.GetString()));
            Assert.True(supports.GetProperty("anchor").GetBoolean());
            Assert.Equal(type is "query" or "post-template" or "query-pagination", supports.GetProperty("layout").GetBoolean());
            Assert.Equal(type is "post-template" or "query-pagination" or "query-no-results", supports.GetProperty("textColor").GetBoolean());
            foreach (var flag in new[] { "padding", "blockGap" })
                Assert.Equal(type == "post-template", supports.GetProperty(flag).GetBoolean());
            Assert.Equal(type == "post-template" ? new[] { "top", "right", "bottom", "left" } : [], supports.GetProperty("margin").EnumerateArray().Select(static item => item.GetString()));
            Assert.Equal(type == "post-template" ? new[] { "color", "width", "style", "radius" } : [], supports.GetProperty("borderControls").EnumerateArray().Select(static item => item.GetString()));
            Assert.Equal(type is "post-template" or "query-pagination" or "query-no-results" ? new[] { "link" } : [], supports.GetProperty("elementColors").EnumerateArray().Select(static item => item.GetString()));
            Assert.True(definition.GetProperty("attributes").TryGetProperty("customCss", out _));
        }

        var authored = PaginationQuery(new { search, perPage = 1, tagName = "section", enhancedPagination = true, layout = new { type = "constrained", contentSize = "600px", wideSize = "900px" } }, "author-query");
        Block[] targets = [authored, authored.Children[0], authored.Children[1], .. authored.Children[1].Children, authored.Children[2]];
        foreach (var (block, index) in targets.Select((block, index) => (block, index)))
        {
            var attrs = block.Attrs is { } original ? JsonNode.Parse(original.GetRawText())!.AsObject() : new JsonObject();
            var shared = JsonNode.Parse("""
                {"align":"wide","customFontSize":"23px","fontFamily":"serif","fontWeight":"650","fontStyle":"italic","lineHeight":"1.6","letterSpacing":"2px","textDecoration":"underline","textTransform":"uppercase",
                 "customTextColor":"#123456","customBackgroundColor":"#abcdef","customGradient":"linear-gradient(30deg,#112233,#aabbcc)",
                 "customPaddingTop":"17px","customMarginBottom":"19px","customBlockGap":"27px","border":{"width":"3px","color":"#445566","style":"solid"},"borderRadius":{"all":"9px"},
                 "elements":{"link":{"color":{"text":"#102030"}}}}
                """)!.AsObject();
            foreach (var field in shared)
                attrs[field.Key] = field.Value?.DeepClone();
            attrs["className"] = "author-" + types[index];
            attrs["anchor"] = "anchor-" + types[index];
            attrs["customCss"] = $"outline:{index + 1}px dotted #778899; & {{ word-spacing:{index + 1}px; }}";
            block.Attrs = JsonSerializer.SerializeToElement(attrs);
        }
        var empty = PaginationQuery(new { search = search + " missing" }, "author-empty");
        empty.Children[2].Attrs = authored.Children[2].Attrs;
        var plain = PaginationQuery(new { search, perPage = 1, enhancedPagination = true }, "author-plain");
        var tree = new BlockTree { Blocks = [authored, empty, plain] };
        var expected = tree.ToJson();
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/page", new { title = "查询作者场景", slug = "query-authoring-scene", status = "published", body = tree }, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var contentPath = "/api/v1/content/page/" + ApiClient.Json(created).GetProperty("id").GetInt64();
        Assert.Equal(expected, BlockTree.Parse(ApiClient.Json(created).GetProperty("body").GetRawText()).ToJson());
        var reopened = await ApiClient.GetAsync(site, contentPath, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, reopened.StatusCode);
        Assert.Equal(expected, BlockTree.Parse(ApiClient.Json(reopened).GetProperty("body").GetRawText()).ToJson());

        // 已保存的独立页面输出作者 CSS；Liquid 内联模板按既有规则剥离自定义 CSS。
        // 链接参数由访客输出推导；安全预览始终停在第一页并把链接变为占位。
        const string authorPath = "/query-authoring-scene";
        var first = await site.SendAsync(authorPath, Ct);
        Assert.Equal(StatusCodes.Status200OK, first.StatusCode);
        using var firstDocument = new HtmlParser().ParseDocument(first.Body);
        var enhanced = firstDocument.QuerySelectorAll("[data-np-query-enhanced='true']");
        Assert.Equal(2, enhanced.Length);
        var keys = enhanced.Select(static item => item.GetAttribute("data-np-query-key")).ToArray();
        Assert.Equal(2, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(enhanced, static item => Assert.Equal(PageParameter(item.QuerySelector(".np-query-pagination-next")!.GetAttribute("href")!), item.GetAttribute("data-np-query-parameter")));
        Assert.Single(firstDocument.QuerySelectorAll("script"), static script => script.TextContent.Contains("netpress.query-navigation", StringComparison.Ordinal));
        var next = firstDocument.QuerySelector(".author-query .np-query-pagination-next")!.GetAttribute("href")!;
        var parameter = PageParameter(next);
        var middlePath = QueryHelpers.AddQueryString(authorPath, parameter, "7");
        var visitor = await site.SendAsync(middlePath, Ct);
        Assert.Equal(StatusCodes.Status200OK, visitor.StatusCode);
        var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render?" + parameter + "=7", new { tree }, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        var previewJson = ApiClient.Json(preview);
        CheckRendered(visitor.Body, null, preview: false);
        CheckRendered(previewJson.GetProperty("html").GetString()!, string.Join('\n', previewJson.GetProperty("styles").EnumerateArray().Select(static item => item.GetString())), preview: true);
        using (var visitorDocument = new HtmlParser().ParseDocument(visitor.Body))
            Assert.Equal(keys, visitorDocument.QuerySelectorAll("[data-np-query-enhanced='true']").Select(static item => item.GetAttribute("data-np-query-key")));
        Assert.Equal(expected, tree.ToJson());

        // 分页默认值在缺省和 null 下均为 flex；文章模板默认 flow，裸 grid 与显式三列分开检查。
        foreach (var mode in new[] { "missing", "null", "grid", "grid3", "responsive", "legacy", "list", "wide", "full", "none" })
        {
            var variant = PaginationQuery(new { search, perPage = 1 }, "layout-query");
            if (mode == "null")
                variant.Children[1].Attrs = JsonSerializer.SerializeToElement(new { layout = (object?)null });
            if (mode is "grid" or "grid3")
            {
                variant.Children[0].Attrs = mode == "grid"
                    ? JsonSerializer.SerializeToElement(new { layout = new { type = "grid" } })
                    : JsonSerializer.SerializeToElement(new { layout = new { type = "grid", columnCount = 3 }, customBlockGap = "31px" });
            }
            if (mode == "responsive")
                variant.Children[0].Attrs = JsonSerializer.SerializeToElement(new { layout = new { type = "grid", columnCount = 3, minimumColumnWidth = "14rem" } });
            if (mode is "legacy" or "list")
            {
                variant.Children[0].Attrs = mode == "legacy"
                    ? JsonSerializer.SerializeToElement(new { className = "is-grid author-class" })
                    : JsonSerializer.SerializeToElement(new { className = "is-grid author-class", layout = new { type = "default" } });
            }
            if (mode is "wide" or "full" or "none")
            {
                variant.Attrs = JsonSerializer.SerializeToElement(new { search, perPage = 1, layout = new { type = "constrained", contentSize = "600px", wideSize = "900px" } });
                variant.Children[0].Attrs = JsonSerializer.SerializeToElement(new { align = mode, layout = new { type = "grid", columnCount = 2 } });
            }
            var variantTree = new BlockTree { Blocks = [variant] };
            var before = variantTree.ToJson();
            await SaveAuthorTemplateAsync(variantTree);
            var page = await site.SendAsync("/", Ct);
            Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
            var rendered = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { tree = variantTree }, admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, rendered.StatusCode);
            var result = ApiClient.Json(rendered);
            foreach (var (html, styles) in new[] { (page.Body, (string?)null), (result.GetProperty("html").GetString()!, string.Join('\n', result.GetProperty("styles").EnumerateArray().Select(static item => item.GetString()))) })
            {
                using var document = new HtmlParser().ParseDocument(html);
                Assert.Empty(document.QuerySelectorAll("[data-np-query-enhanced]"));
                var css = styles ?? string.Join('\n', document.QuerySelectorAll("style").Select(static item => item.TextContent));
                Assert.Contains("is-layout-flex", document.QuerySelector("nav.np-query-pagination")!.ClassList);
                AssertLayout(document.QuerySelector("nav.np-query-pagination")!, css, "display:flex");
                var list = document.QuerySelector("ul.np-post-template")!;
                Assert.Contains(mode is "grid" or "grid3" or "responsive" or "legacy" or "wide" or "full" or "none" ? "is-layout-grid" : "is-layout-flow", list.ClassList);
                var layoutKey = Assert.Single(list.ClassList, static value => value.StartsWith("np-layout-", StringComparison.Ordinal));
                var phoneRule = $"@media (max-width:600px){{.{layoutKey}{{grid-template-columns:1fr}}}}";
                if (mode is "grid" or "grid3" or "wide" or "full" or "none")
                    Assert.Contains(phoneRule, css, StringComparison.Ordinal);
                else
                    Assert.DoesNotContain(phoneRule, css, StringComparison.Ordinal);
                if (mode is "wide" or "full" or "none")
                {
                    Assert.Equal(mode == "wide", list.ClassList.Contains("alignwide"));
                    Assert.Equal(mode == "full", list.ClassList.Contains("alignfull"));
                    Assert.DoesNotContain("alignnone", list.ClassList);
                    AssertLayout(document.QuerySelector(".np-query")!, css, "--np-parent-wide:900px");
                }
                if (mode is "legacy" or "list")
                    Assert.Contains("author-class", list.ClassList);
                AssertLayout(list, css, mode switch
                {
                    "grid" => "grid-template-columns:repeat(3,minmax(0,1fr))",
                    "grid3" => "display:grid;gap:31px;grid-template-columns:repeat(3,minmax(0,1fr))",
                    "responsive" => "grid-template-columns:repeat(auto-fill,minmax(max(min(14rem,100%),",
                    "legacy" => "grid-template-columns:repeat(auto-fill,minmax(min(14rem,100%),1fr))",
                    "wide" or "full" or "none" => "grid-template-columns:repeat(2,minmax(0,1fr))",
                    _ => "--np-parent-block-gap:var(--np-post-template-gap,1.25em)",
                });
                if (mode == "grid")
                    AssertLayout(list, css, "gap:var(--np-post-template-gap,1.25em)");
            }
            Assert.Equal(before, variantTree.ToJson());
        }

        // 真值与对象能力均可启用；即使不兼容块藏在模板内部也必须关闭，且预览不排局部翻页资源。
        foreach (var candidate in new[] { "true", "object", "false", "object-false", "null", "missing", "core/freeform", "core/shortcode", "vendor/unknown" })
        {
            await using var scope = site.CreateScope();
            var services = scope.ServiceProvider;
            var renderer = services.GetRequiredService<IBlockRenderer>();
            var queue = Assert.IsType<AssetQueue>(services.GetRequiredService<IAssetQueue>());
            var scripts = queue.InlineScripts.Count;
            var block = PaginationQuery(new { search, perPage = 1, enhancedPagination = true }, "compatibility-query");
            block.Children[0].Children = [new Block { Type = "core/group", Children = [new Block { Type = candidate.Contains('/') ? candidate : "tests/navigation-" + candidate }] }];
            var before = new BlockTree { Blocks = [block] }.ToJson();
            var accessor = services.GetRequiredService<IHttpContextAccessor>();
            var previous = accessor.HttpContext;
            accessor.HttpContext = new DefaultHttpContext { RequestServices = services };
            try
            {
                var previewResult = await renderer.RenderBlockAsync(block, new BlockRenderOptions { Preview = true }, Ct);
                Assert.DoesNotContain("data-np-query-enhanced", previewResult.Html.Value, StringComparison.Ordinal);
                Assert.Equal(scripts, queue.InlineScripts.Count);
                var visitorResult = await renderer.RenderBlockAsync(block, cancellationToken: Ct);
                Assert.Equal(candidate is "true" or "object", visitorResult.Html.Value.Contains("data-np-query-enhanced=\"true\"", StringComparison.Ordinal));
                Assert.Equal(scripts + (candidate is "true" or "object" ? 1 : 0), queue.InlineScripts.Count);
                await renderer.RenderBlockAsync(block, cancellationToken: Ct);
                Assert.Equal(scripts + (candidate is "true" or "object" ? 1 : 0), queue.InlineScripts.Count);
                Assert.Equal(before, new BlockTree { Blocks = [block] }.ToJson());
            }
            finally
            {
                accessor.HttpContext = previous;
            }
        }

        async Task SaveAuthorTemplateAsync(BlockTree body)
        {
            await using var scope = site.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/index.liquid", "{% layout 'base' %}{% blocks '" + body.ToJson() + "' %}", Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        void CheckRendered(string html, string? styles, bool preview)
        {
            using var document = new HtmlParser().ParseDocument(html);
            Assert.Equal(preview ? 0 : 2, document.QuerySelectorAll("[data-np-query-enhanced='true']").Length);
            var css = styles ?? string.Join('\n', document.QuerySelectorAll("style").Select(static item => item.TextContent));
            string[] tags = ["SECTION", "UL", "NAV", "A", "DIV", "A", "DIV"];
            foreach (var (type, index) in types.Select((type, index) => (type, index)))
            {
                if (preview && type == "query-pagination-previous")
                {
                    Assert.Empty(document.QuerySelectorAll(".author-" + type));
                    continue;
                }
                var element = Assert.Single(document.QuerySelectorAll(".author-" + type));
                Assert.Equal(tags[index], element.TagName);
                Assert.Equal("anchor-" + type, element.Id);
                var style = element.GetAttribute("style") ?? "";
                var scoped = BlockCss.Scoped(targets[index].GetString("customCss"))!.Value;
                Assert.Contains(scoped.ClassName, element.ClassList);
                Assert.Contains(scoped.Stylesheet, css, StringComparison.Ordinal);
                foreach (var declaration in new[] { "font-size:23px", "font-family:var(--np-font-family-serif)", "font-weight:650", "font-style:italic", "line-height:1.6", "letter-spacing:2px", "text-decoration:underline", "text-transform:uppercase", "background-image:linear-gradient(30deg,#112233,#aabbcc)" })
                {
                    if (type == "query")
                        Assert.DoesNotContain(declaration, style, StringComparison.Ordinal);
                    else
                        Assert.Contains(declaration, style, StringComparison.Ordinal);
                }
                Assert.Equal(type is "post-template" or "query-pagination" or "query-no-results", style.Contains("color:#123456", StringComparison.Ordinal));
                foreach (var declaration in new[] { "padding-top:17px", "margin-bottom:19px", "border-width:3px", "border-radius:9px" })
                    Assert.Equal(type == "post-template", style.Contains(declaration, StringComparison.Ordinal));
                var colorScope = BlockElements.Scoped(targets[index].Attrs!.Value.GetProperty("elements"))!.Value;
                if (type is "post-template" or "query-pagination" or "query-no-results")
                {
                    Assert.Contains(colorScope.ClassName, element.ClassList);
                    Assert.Contains(colorScope.Stylesheet, css, StringComparison.Ordinal);
                }
                else
                {
                    Assert.DoesNotContain(colorScope.ClassName, element.ClassList);
                }
            }
            AssertLayout(document.QuerySelector(".author-post-template")!, css, "--np-parent-block-gap:27px");
            AssertLayout(document.QuerySelector(".author-query")!, css, "--np-parent-content:600px");
            AssertLayout(document.QuerySelector(".author-query-pagination")!, css, "display:flex");
            var sibling = document.QuerySelectorAll(".np-query")[2];
            Assert.Empty(sibling.QuerySelectorAll("[class*='np-custom-css-']"));
            Assert.DoesNotContain("#778899", sibling.OuterHtml, StringComparison.Ordinal);
            Assert.Equal(preview ? "1" : "7", document.QuerySelector(".author-query-pagination-numbers .current")!.TextContent);
            if (preview)
                Assert.All(document.QuerySelectorAll(".np-query-pagination a"), static link => Assert.Equal("#", link.GetAttribute("href")));
        }

        static void AssertLayout(AngleSharp.Dom.IElement element, string css, string declaration)
        {
            var key = Assert.Single(element.ClassList, static value => value.StartsWith("np-layout-", StringComparison.Ordinal));
            var start = css.IndexOf("." + key + (element.ClassList.Contains("is-layout-flow") || element.ClassList.Contains("is-layout-constrained") ? ">*" : "") + "{", StringComparison.Ordinal);
            Assert.True(start >= 0, "真实目标必须引用输出的布局规则：" + key);
            Assert.Contains(declaration, css[start..css.IndexOf('}', start)], StringComparison.Ordinal);
        }
    }

    /// <summary>完整的文章模板、三个分页子区块和空结果提示。</summary>
    private static Block PaginationQuery(object attrs, string? id = null, int? midSize = null, string arrow = "arrow") => new()
    {
        Type = "core/query",
        Id = id,
        Attrs = JsonSerializer.SerializeToElement(attrs),
        Children =
        [
            new Block { Type = "core/post-template", Children = [new Block { Type = "core/post-title" }] },
            new Block
            {
                Type = "core/query-pagination",
                Attrs = JsonSerializer.SerializeToElement(new { paginationArrow = arrow, showLabel = false }),
                Children =
                [
                    new Block { Type = "core/query-pagination-previous", Attrs = JsonSerializer.SerializeToElement(new { label = "<strong>返回</strong>" }) },
                    new Block { Type = "core/query-pagination-numbers", Attrs = midSize is { } size ? JsonSerializer.SerializeToElement(new { midSize = size }) : null },
                    new Block { Type = "core/query-pagination-next", Attrs = JsonSerializer.SerializeToElement(new { label = "<em>继续</em>" }) },
                ],
            },
            new Block { Type = "core/query-no-results", Children = [BlockTree.Paragraph("本查询没有结果")] },
        ],
    };

    /// <summary>按 CSS class 找子元素，保留文档顺序。</summary>
    private static XElement[] Elements(XElement root, string className) => root.Descendants().Where(element => ((string?)element.Attribute("class") ?? "").Split(' ').Contains(className, StringComparer.Ordinal)).ToArray();

    /// <summary>文章标题的完整序列。</summary>
    private static string[] Titles(XElement root) => Elements(root, "np-post-title").Select(static element => element.Value).ToArray();

    /// <summary>浏览器解码后的分页链接。</summary>
    private static string Href(XElement root, string className) => (string)Assert.Single(Elements(root, className)).Attribute("href")!;

    /// <summary>从首次下一页链接解析这个查询实例的分页参数。</summary>
    private static string PageParameter(string href) => Assert.Single(QueryHelpers.ParseQuery(new Uri("https://example.test" + href).Query).Keys, static key => key.StartsWith("query-", StringComparison.Ordinal) && key.EndsWith("-page", StringComparison.Ordinal));

    /// <summary>登记一个返回「晴」的数据源与带缓存的查询容器；重名数据源登记被拒。</summary>
    public sealed class WeatherBindingPlugin : Plugin
    {
        /// <summary>被拒的登记（显示名）。</summary>
        public static List<string> Refused { get; } = [];

        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            Refused.Clear();
            shell.Hooks.Filter(ContentHooks.Body.For("post"), static (body, content) => content.Id != TitleFillContentId ? body
                : new Html(body.Value.Length == 0 ? "正文过滤填空" : body.Value.Contains("]]&gt;", StringComparison.Ordinal) ? "正文过滤已转义" : "正文过滤未转义"), id: "post-content-body-probe");
            shell.Blocks.Add("tests/post-content-root-hook", b => b.Title("正文根探针").Attribute(BlockAttributeDefinition.Text("raw", defaultValue: null)).Hook(BlockHookAnchors.PostContent, BlockHookPosition.After).RenderWith<PostContentHookProbe>());
            shell.Hooks.Filter(BlockHooks.Hooked, static (names, args) => args.Options.Context.ContainsKey("tests/post-content-hooks") ? names : [.. names.Where(static name => name != "tests/post-content-root-hook")], id: "post-content-root-probe-only");
            shell.Hooks.Filter(ContentHooks.Title.For("post"), static (title, content) => content.Id == TitleFillContentId ? "空标题由过滤器填入"
                : title == "标题过滤置空" ? "" : title.Contains("标题过滤探针", StringComparison.Ordinal) ? title + " <b>过滤</b> &尾" : title, id: "post-title-display");
            shell.Blocks.Add("tests/cached-query-wrapper", block => block.Title("缓存查询容器")
                .Content(BlockContent.Blocks())
                .Cache(new BlockCache { Vary = ["attrs"] })
                .RenderWith<CachedQueryWrapper>());
            foreach (var (name, flag) in new (string Name, JsonElement? Flag)[]
            {
                ("true", JsonSerializer.SerializeToElement(true)),
                ("object", JsonSerializer.SerializeToElement(new { clientNavigation = true })),
                ("false", JsonSerializer.SerializeToElement(false)),
                ("object-false", JsonSerializer.SerializeToElement(new { clientNavigation = false })),
                ("null", JsonSerializer.SerializeToElement<object?>(null)),
                ("missing", null),
            })
            {
                shell.Blocks.Add("tests/navigation-" + name, block => block.Title("局部翻页能力探针")
                    .Supports(new BlockSupports { Interactivity = flag }).RenderWith<CachedQueryWrapper>());
            }
            shell.Bindings.Add(new BlockBindingSource { Name = "tests/weather", Label = "天气", GetValue = static _ => ValueTask.FromResult<BlockBindingValue?>(BlockBindingValue.Text("晴")) });
            shell.Bindings.Add(new BlockBindingSource { Name = "tests/date", Label = "日期探针", GetValue = static context => ValueTask.FromResult<BlockBindingValue?>(context.Binding.Arg("value") is { } value ? BlockBindingValue.Text(value) : null) });
            try
            {
                shell.Bindings.Add(new BlockBindingSource { Name = "tests/weather", Label = "重复", GetValue = static _ => ValueTask.FromResult<BlockBindingValue?>(null) });
            }
            catch (InvalidOperationException)
            {
                Refused.Add("重复");
            }
        }
    }

    /// <summary>父输出带缓存声明，用于验证查询与同步样板子树保持动态渲染。</summary>
    public sealed class CachedQueryWrapper : BlockRenderer
    {
        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return ValueTask.FromResult(new Html("<section>" + context.ChildrenHtml.Value + "</section>"));
        }
    }

    /// <summary>只在显式正文探针上下文启用的根钩子。</summary>
    public sealed class PostContentHookProbe : BlockRenderer
    {
        public override ValueTask<Html> RenderAsync(BlockRenderContext context) => ValueTask.FromResult(new Html(context.Block.GetString("raw") ?? "<span>正文根钩子</span>"));
    }
}
