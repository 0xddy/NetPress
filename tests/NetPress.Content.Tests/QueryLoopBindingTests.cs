using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Sites;
using NetPress.Themes;
using NetPress.Users;
using EventsSample = NetPress.Samples.Events.EventsPlugin;

namespace NetPress.Contents.Tests;

/// <summary>
/// 区块上下文、查询循环与绑定（42 第 3 周）。一条场景——首页模板用查询循环列出「新闻」分类最新三篇（标题链接、站点格式的日期、摘要、
/// 受密码保护的不给摘要、特色图、作者）；分类模板「沿用主查询」；活动正文里的段落绑到「地点」字段，改字段前台跟着变（纯文本会编码），
/// 标题绑到内容本身、段落绑到站点名，没登记的数据源与没有的字段保留原值；插件登记的数据源也能用；REST 存取区块树时绑定原样往返。
/// 同站点的独立文章验证日期与标题双向排序、四种置顶语义、分页排除当前文章、草稿过滤与 REST 标题倒序。
/// 同一批文章验证多分类法包含排除、ID 与 slug 并集、后代开关、默认 JSON 字段与旧条件叠加的真实渲染。
/// </summary>
public sealed class QueryLoopBindingTests
{
    private const string Loop = """{"v":1,"blocks":[{"type":"core/query","attrs":{"taxonomy":"category","terms":"news","perPage":3},"children":[{"type":"core/post-template","children":[{"type":"core/post-title","attrs":{"level":3,"isLink":true}},{"type":"core/post-date"},{"type":"core/post-excerpt"},{"type":"core/post-featured-image","attrs":{"size":"full"}},{"type":"core/post-author","attrs":{"prefix":"作者："}}]}]}]}""";

    private const string Inherit = """{"v":1,"blocks":[{"type":"core/query","attrs":{"inherit":true},"children":[{"type":"core/post-template","children":[{"type":"core/post-title"}]}]}]}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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
        Assert.Contains("<ul class=\"np-post-template\">", home, StringComparison.Ordinal);
        Assert.Contains("<h3 class=\"np-post-title\"><a href=\"/news-4\">新闻四</a></h3>", home, StringComparison.Ordinal);
        Assert.True(home.IndexOf("新闻四", StringComparison.Ordinal) < home.IndexOf("新闻三", StringComparison.Ordinal) && home.IndexOf("新闻三", StringComparison.Ordinal) < home.IndexOf("新闻二", StringComparison.Ordinal));
        Assert.DoesNotContain("新闻一", home, StringComparison.Ordinal);   // 只要最新三篇
        Assert.DoesNotContain("杂谈", home, StringComparison.Ordinal);     // 别的分类
        Assert.Contains("<time datetime=\"2025-10-04T02:00:00Z\">2025年10月4日</time>", home, StringComparison.Ordinal);
        Assert.Contains("新闻四的正文。", home, StringComparison.Ordinal);   // 没写摘要从正文截
        Assert.Contains("第三篇的摘要", home, StringComparison.Ordinal);
        Assert.Contains("无法提供摘要。这是一篇受保护的文章。", home, StringComparison.Ordinal);
        Assert.Equal(1, home.Split("<figure class=\"np-post-featured-image\">").Length - 1);
        Assert.Equal(3, home.Split("<span class=\"np-post-author__prefix\">作者：</span>").Length - 1);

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
        Assert.All((string[])["新闻一", "新闻二", "新闻三", "新闻四"], title => Assert.Contains($"<h2 class=\"np-post-title\">{title}</h2>", category, StringComparison.Ordinal));
        Assert.DoesNotContain("杂谈", category, StringComparison.Ordinal);

        // 编辑器预览：单块预览带上下文就是那一篇
        long postId;
        await using (var scope = site.CreateScope())
        {
            postId = (await scope.ServiceProvider.GetRequiredService<IContentStore>().FindAsync("post", "news-4", Ct))!.Id;
        }

        var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = new { type = "core/post-title" }, context = new { contentId = postId, contentType = "post" } }, users.Author, cancellationToken: Ct);
        Assert.Equal("<h2 class=\"np-post-title\">新闻四</h2>", ApiClient.Json(preview).GetProperty("html").GetString()!.Trim());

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

        async Task<string[]> RenderQueryTitlesAsync(object attrs, long? currentId = null)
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
                context = new { contentId = currentId, contentType = "post" },
            }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            var html = ApiClient.Json(response).GetProperty("html").GetString()!;
            return XDocument.Parse(html).Descendants("h2").Select(static heading => heading.Value).ToArray();
        }
    }

    /// <summary>登记一个返回「晴」的数据源；重名登记被拒。</summary>
    public sealed class WeatherBindingPlugin : Plugin
    {
        /// <summary>被拒的登记（显示名）。</summary>
        public static List<string> Refused { get; } = [];

        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            Refused.Clear();
            shell.Bindings.Add(new BlockBindingSource { Name = "tests/weather", Label = "天气", GetValue = static _ => ValueTask.FromResult<BlockBindingValue?>(BlockBindingValue.Text("晴")) });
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
}
