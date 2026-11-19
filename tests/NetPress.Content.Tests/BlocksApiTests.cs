using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Routing;

namespace NetPress.Contents.Tests;

/// <summary>登记两个区块与一条区块样式的插件，覆盖默认与显式锁定能力，活动卡片属性按 event → showMap 的声明顺序。</summary>
public sealed class AcmePlugin : Plugin
{
    /// <summary>这个插件登记的区块名。</summary>
    public const string EventCard = "acme/event-card";

    /// <summary>显式关闭锁定控件并开启模板锁定的容器区块名。</summary>
    public const string Group = "acme/group";

    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Blocks.Add(EventCard, b => b
            .Title("活动卡片")
            .Category(BlockCategories.Widgets)
            .Icon("calendar")
            .Attribute(BlockAttributeDefinition.Ref("event", "content:event", "活动"))
            .Attribute(BlockAttributeDefinition.Boolean("showMap", "显示地图"))
            .Supports(new BlockSupports { Align = ["wide", "full"], BackgroundColor = true, Anchor = true })
            .Editor("admin/event-card.js", "admin/event-card.css"));
        shell.Registry<IBlockStyleRegistry>().AddStyle(EventCard, "wide", "宽卡");
        shell.Blocks.Add(Group, b => b
            .Title("分组")
            .Content(BlockContent.Blocks())
            .Supports(new BlockSupports { Lock = false, TemplateLock = true }));
    }
}

/// <summary>
/// <c>GET /api/v1/blocks</c>（38 第 2 周），一个站点走完：全部区块定义，编辑器按它生成 schema 与控件。要登录；
/// 字段一律出现、顺序固定，区块样式并在定义的 <c>styles</c> 里，纯文本属性带 <c>plain</c>；
/// 响应带内容哈希的强 ETag，带 <c>If-None-Match</c> 回来是 304，换一个标签就重新给正文。
/// 锁定能力与 SDK 定义一致，内容写入按调用者权限授权。
/// </summary>
public sealed class BlocksApiTests
{
    [Fact]
    public async Task 页面索引和页面列表按公开状态与父级显示并跟随站点变化()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(PageListFieldsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        async Task<Content> Add(string title, int order, long? parent = null, string status = ContentStatus.Published, string? password = null)
        {
            var result = await store.SaveAsync(new ContentDraft("page")
            {
                Title = title,
                SortOrder = order,
                ParentId = parent,
                Status = status,
                Password = password,
                Body = BlockTree.FromText("正文：" + title),
                Fields = new Dictionary<string, JsonElement> { ["link_hint"] = JsonSerializer.SerializeToElement(title) },
            }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.Content!;
        }
        var root = await Add("列表根页", 0);
        var last = await Add("B & C", 1, root.Id);
        var first = await Add("A <child>", 1, root.Id);
        var grandchild = await Add("公开有密码", 3, first.Id, password: "protected-content");
        await Add("草稿", 0, root.Id, ContentStatus.Draft);
        const string path = "/api/v1/blocks/page-list?pageSize=2";
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, path, cancellationToken: Ct)).StatusCode);
        var ids = new List<long>();
        for (var page = 1; ; page++)
        {
            var result = ApiClient.Json(await ApiClient.GetAsync(site, path + "&page=" + page, users.Subscriber, cancellationToken: Ct));
            foreach (var entry in result.GetProperty("items").EnumerateArray())
            {
                Assert.Equal(["id", "parentId", "title", "url"], entry.EnumerateObject().Select(property => property.Name));
                ids.Add(entry.GetProperty("id").GetInt64());
            }
            if (page >= result.GetProperty("totalPages").GetInt32())
                break;
        }
        Assert.Equal([root.Id, first.Id, last.Id, grandchild.Id], ids);
        var router = scope.ServiceProvider.GetRequiredService<IPermalinkRouter>();
        var outlines = Assert.IsAssignableFrom<IContentOutlineStore>(store);
        var custom = new FullContentRouter(router);
        var declining = new DecliningSlugRouter(router);
        var capable = new SlugRouter(router);
        for (var page = 1; page <= 3; page++)
        {
            var query = ContentQuery.For("page").WithStatus(ContentStatus.Published).OrderBy(ContentOrder.SortOrder).Paged(page, 2);
            var full = await store.QueryAsync(query, Ct);
            var outline = await outlines.QueryOutlineAsync(query, Ct);
            Assert.Equal((full.Page, full.PageSize, full.Total, full.TotalPages, full.HasNext),
                (outline.Page, outline.PageSize, outline.Total, outline.TotalPages, outline.HasNext));
            Assert.Equal(full.Items.Select(static c => new ContentOutline(c.Id, c.ParentId, c.Type, c.Slug, c.Title)), outline.Items);
            var projected = await store.ReadPublishedPageLinksAsync(router, page, 2, Ct);
            var expected = full.Items.Select(c => new PageListEntry(c.Id, c.ParentId, c.Title, router.PermalinkFor(c)!));
            Assert.Equal(expected, projected.Items);
            Assert.Equal((full.Total, full.HasNext), (projected.Total, projected.HasNext));
            var fallback = await store.ReadPublishedPageLinksAsync(custom, page, 2, Ct);
            var denied = await store.ReadPublishedPageLinksAsync(declining, page, 2, Ct);
            var bySlug = await store.ReadPublishedPageLinksAsync(capable, page, 2, Ct);
            Assert.Equal(projected.Items, fallback.Items);
            Assert.Equal(projected.Items, denied.Items);
            Assert.Equal(projected.Items, bySlug.Items);
        }
        Assert.Equal(4, custom.FullContentCalls);
        Assert.Equal(4, declining.FullContentCalls);
        Assert.Equal(0, capable.FullContentCalls);
        var renderer = scope.ServiceProvider.GetRequiredService<IBlockRenderer>();
        Block List(long parent) => new() { Type = "core/page-list", Attrs = JsonSerializer.SerializeToElement(new { parentPageID = parent, anchor = "pages" }) };
        async Task<AngleSharp.Dom.IDocument> Render(Block block, long? current = null) =>
            new AngleSharp.Html.Parser.HtmlParser().ParseDocument((await renderer.RenderBlockAsync(block,
                new BlockRenderOptions { Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = current } }, Ct)).Html.Value);
        using (var filtered = await Render(List(root.Id), grandchild.Id))
        {
            Assert.Equal(["A <child>", "公开有密码", "B & C"], filtered.QuerySelectorAll("#pages a").Select(a => a.TextContent));
            Assert.Empty(filtered.QuerySelectorAll("button"));
            Assert.Contains("公开有密码", filtered.QuerySelector("#pages > li > ul")!.TextContent, StringComparison.Ordinal);
            Assert.Equal("公开有密码", filtered.QuerySelector("li.current-menu-ancestor .current-menu-item > a[aria-current=page]")!.TextContent);
        }
        using (var missing = await Render(List(-1)))
            Assert.Null(missing.QuerySelector("ul"));
        using (var leaf = await Render(List(last.Id)))
            Assert.Null(leaf.QuerySelector("ul"));
        var nav = new Block { Type = "core/navigation", Children = [List(root.Id)], Attrs = JsonSerializer.SerializeToElement(new { overlayMenu = "never" }) };
        using (var nested = await Render(nav))
            Assert.Single(nested.QuerySelectorAll("nav #pages button.np-navigation__toggle"));
        var submenu = new Block { Type = "core/navigation-submenu", Attrs = JsonSerializer.SerializeToElement(new { label = "目录" }), Children = [List(root.Id)] };
        using (var nested = await Render(new Block { Type = nav.Type, Attrs = nav.Attrs, Children = [submenu] }))
        {
            Assert.Equal(2, nested.QuerySelectorAll("nav > ul > li > ul > li").Length);
            Assert.Null(nested.QuerySelector("ul.np-navigation__submenu-list > ul"));
        }
        await Add("新增子页", 0, last.Id);
        using var changed = await Render(List(last.Id));
        Assert.Equal("新增子页", changed.QuerySelector("#pages a")!.TextContent);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Acme 插件在当前 Shell 里的版本（合成清单给的 1.0.0，不写死）。</summary>
    private static string AcmeVersion => TypePluginSource.Describe(typeof(AcmePlugin)).Version.ToNormalizedString();

    private static JsonSerializerOptions Canonical { get; } = new(JsonSerializerOptions.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public async Task 区块定义要登录按契约序列化并带强ETag()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // —— 步骤：要登录才能读 ——
        // 匿名读不到
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/blocks", cancellationToken: Ct)).StatusCode);

        // 登录的订阅者就能读（编辑器要的是 schema，不是内容权限）
        var response = await ApiClient.GetAsync(site, "/api/v1/blocks", users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal("private, no-cache", response.Headers.CacheControl.ToString());

        // —— 步骤：按契约序列化 ——
        var items = ApiClient.Json(response).GetProperty("items");
        var card = items.EnumerateArray().Single(static i => i.GetProperty("name").GetString() == AcmePlugin.EventCard);

        // 字段一律出现、顺序固定；属性是按声明顺序的对象；没有缺省值的属性不写 default
        Assert.Equal(
            new[]
            {
                "name", "title", "description", "category", "icon", "keywords", "version", "attributes", "content", "supports",
                "parent", "ancestor", "providesContext", "usesContext", "render", "editor", "editorStyle", "style", "viewModule", "styles", "variations", "pluginId", "blockHooks",
            },
            card.EnumerateObject().Select(static p => p.Name));
        Assert.Equal(["event", "showMap"], card.GetProperty("attributes").EnumerateObject().Select(static p => p.Name));

        var expected = $$"""
            {
              "name": "acme/event-card",
              "title": "活动卡片",
              "description": null,
              "category": "widgets",
              "icon": "calendar",
              "keywords": [],
              "version": 1,
              "attributes": {
                "event": {
                  "type": "ref",
                  "title": "活动",
                  "required": false,
                  "values": [],
                  "min": null,
                  "max": null,
                  "maxLength": null,
                  "pattern": null,
                  "items": null,
                  "to": "content:event"
                },
                "showMap": {
                  "type": "boolean",
                  "title": "显示地图",
                  "default": false,
                  "required": false,
                  "values": [],
                  "min": null,
                  "max": null,
                  "maxLength": null,
                  "pattern": null,
                  "items": null,
                  "to": null
                }
              },
              "content": { "kind": "none", "attribute": null, "allowed": [] },
              "supports": {
                "contentRole": false,
                "align": [ "wide", "full" ],
                "backgroundColor": true,
                "textColor": false,
                "elementColors": [],
                "shadow": false,
                "borderControls": [],
                "gradients": false,
                "fontSize": false,
                "fontFamily": false,
                "fontWeight": false,
                "fontStyle": false,
                "lineHeight": false,
                "letterSpacing": false,
                "textDecoration": false,
                "textTransform": false,
                "textIndent": false,
                "textColumns": false,
                "writingMode": false,
                "fitText": false,
                "padding": false,
                "margin": [],
                "minHeight": false,
                "minWidth": false,
                "aspectRatio": false,
                "layout": false,
                "layoutJustification": true,
                "blockGap": false,
                "blockGapAxes": false,
                "anchor": true,
                "className": true,
                "inserter": true,
                "lock": true,
                "renaming": true,
                "visibility": true,
                "templateLock": false
              },
              "parent": [],
              "ancestor": [],
              "providesContext": [],
              "usesContext": [],
              "render": "none",
              "editor": "/_plugins/netpress.tests.acme-plugin/{{AcmeVersion}}/admin/event-card.js",
              "editorStyle": "/_plugins/netpress.tests.acme-plugin/{{AcmeVersion}}/admin/event-card.css",
              "style": null,
              "viewModule": null,
              "styles": [ { "name": "wide", "label": "宽卡" } ],
              "variations": [],
              "pluginId": "netpress.tests.acme-plugin",
              "blockHooks": {}
            }
            """;
        Assert.Equal(Compact(JsonDocument.Parse(expected).RootElement), Compact(card));

        // —— 步骤：SDK 锁定能力按值映射，核心结构容器开启模板锁定 ——
        var registry = site.Shell.Services.GetRequiredService<IBlockRegistry>();
        Assert.Equal(registry.All.Select(static definition => definition.Name).Order(StringComparer.Ordinal), items.EnumerateArray().Select(static item => item.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        Assert.Equal(items.GetArrayLength(), items.EnumerateArray().Select(static item => item.GetProperty("name").GetString()).Distinct(StringComparer.Ordinal).Count());
        foreach (var item in items.EnumerateArray())
        {
            var definition = registry.Find(item.GetProperty("name").GetString()!);
            Assert.NotNull(definition);
            var supports = item.GetProperty("supports");
            Assert.Equal(definition.Supports.Lock, supports.GetProperty("lock").GetBoolean());
            Assert.Equal(definition.Supports.TemplateLock, supports.GetProperty("templateLock").GetBoolean());
            Assert.Equal(definition.Supports.Renaming, supports.GetProperty("renaming").GetBoolean());
            Assert.Equal(definition.Supports.Visibility, supports.GetProperty("visibility").GetBoolean());
        }

        var core = items.EnumerateArray().Where(static i => i.GetProperty("name").GetString()!.StartsWith("core/", StringComparison.Ordinal)).ToArray();
        Assert.Equal(CoreBlocks.Names.Order(StringComparer.Ordinal), core.Select(static item => item.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        // 原生结构叶子禁止单独锁定，其余核心定义仍必须开放锁定。
        Assert.All(core, static i => Assert.Equal(i.GetProperty("name").GetString() is not ("core/accordion-heading" or "core/accordion-panel" or "core/tab-list" or "core/tab-panels"), i.GetProperty("supports").GetProperty("lock").GetBoolean()));
        Assert.Equal(
            ["core/accordion-panel", "core/column", "core/columns", "core/cover", "core/group", "core/media-text"],
            core.Where(static i => i.GetProperty("supports").GetProperty("templateLock").GetBoolean()).Select(static i => i.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        var groupSupports = items.EnumerateArray().Single(static i => i.GetProperty("name").GetString() == AcmePlugin.Group).GetProperty("supports");
        Assert.False(groupSupports.GetProperty("lock").GetBoolean());
        Assert.True(groupSupports.GetProperty("templateLock").GetBoolean());

        // 封面是实际核心容器；空封面的实测缺省遮罩为 100，图片转换另存 50。
        var cover = core.Single(static item => item.GetProperty("name").GetString() == "core/cover");
        Assert.Equal("renderer", cover.GetProperty("render").GetString());
        Assert.Equal("blocks", cover.GetProperty("content").GetProperty("kind").GetString());
        Assert.Empty(cover.GetProperty("content").GetProperty("allowed").EnumerateArray());
        var dimRatio = cover.GetProperty("attributes").GetProperty("dimRatio");
        Assert.Equal(100, dimRatio.GetProperty("default").GetInt32());
        Assert.Equal(0, dimRatio.GetProperty("min").GetInt32());
        Assert.Equal(100, dimRatio.GetProperty("max").GetInt32());
        Assert.True(cover.GetProperty("supports").GetProperty("minHeight").GetBoolean());
        Assert.True(cover.GetProperty("supports").GetProperty("padding").GetBoolean());

        // plain：代码区块的 text 是「纯文本的行内内容」（不清洗、输出时整段编码），编辑器据此按纯文本编辑；
        // 普通富文本不带这个字段（只有 true 时才序列化）
        var code = items.EnumerateArray().Single(static i => i.GetProperty("name").GetString() == "core/code").GetProperty("attributes").GetProperty("text");
        Assert.Equal("richtext", code.GetProperty("type").GetString());
        Assert.True(code.GetProperty("plain").GetBoolean());
        var source = core.Single(static item => item.GetProperty("name").GetString() == "core/markdown").GetProperty("attributes").GetProperty("source");
        Assert.True(source.GetProperty("plain").GetBoolean());
        var paragraph = items.EnumerateArray().Single(static i => i.GetProperty("name").GetString() == "core/paragraph").GetProperty("attributes").GetProperty("text");
        Assert.Equal("richtext", paragraph.GetProperty("type").GetString());
        Assert.False(paragraph.TryGetProperty("plain", out _));

        // —— 步骤：带 If-None-Match 回来是 304 ——
        var etag = response.Headers.ETag.ToString();
        Assert.StartsWith("\"", etag, StringComparison.Ordinal);
        Assert.EndsWith("\"", etag, StringComparison.Ordinal);
        Assert.DoesNotContain("W/", etag, StringComparison.Ordinal);

        var again = await ApiClient.GetAsync(site, "/api/v1/blocks", users.Subscriber, ApiClient.Headers(("If-None-Match", etag)), Ct);
        Assert.Equal(StatusCodes.Status304NotModified, again.StatusCode);
        Assert.Equal(etag, again.Headers.ETag.ToString());
        Assert.Equal("", again.Body);

        // 换一个标签就重新给正文
        var stale = await ApiClient.GetAsync(site, "/api/v1/blocks", users.Subscriber, ApiClient.Headers(("If-None-Match", "\"nope\"")), Ct);
        Assert.Equal(StatusCodes.Status200OK, stale.StatusCode);
        Assert.Equal(response.Body, stale.Body);

        // —— 步骤：锁定属性按普通内容保存，内容写入仍按用户权限授权 ——
        using var lockedPost = JsonDocument.Parse($$"""
            {
              "title": "锁定区块",
              "body": {
                "v": 1,
                "blocks": [
                  {
                    "type": "{{AcmePlugin.Group}}",
                    "attrs": { "lock": { "move": true, "remove": true }, "templateLock": "all" },
                    "children": [
                      { "type": "core/paragraph", "attrs": { "text": "正文", "lock": { "move": true, "remove": true } } },
                      { "type": "core/cover", "attrs": { "src": "/converted.png", "dimRatio": 50, "contentPosition": "bottom right", "focalPoint": { "x": 0.2, "y": 0.8 }, "minHeight": "100vh", "templateLock": "all" },
                        "children": [{ "type": "core/paragraph", "attrs": { "text": "封面子正文" } }] }
                    ]
                  }
                ]
              }
            }
            """);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", lockedPost.RootElement, users.Subscriber, cancellationToken: Ct)).StatusCode);
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", lockedPost.RootElement, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var saved = ApiClient.Json(created);
        var savedGroup = Assert.Single(saved.GetProperty("body").GetProperty("blocks").EnumerateArray());
        Assert.True(savedGroup.GetProperty("attrs").GetProperty("lock").GetProperty("move").GetBoolean());
        Assert.True(savedGroup.GetProperty("attrs").GetProperty("lock").GetProperty("remove").GetBoolean());
        Assert.Equal("all", savedGroup.GetProperty("attrs").GetProperty("templateLock").GetString());
        Assert.Equal(2, savedGroup.GetProperty("children").GetArrayLength());
        var savedParagraph = savedGroup.GetProperty("children")[0];
        Assert.True(savedParagraph.GetProperty("attrs").GetProperty("lock").GetProperty("remove").GetBoolean());

        // 图片转换后的半透明遮罩与嵌套内容经实际保存读取保持独立结构。
        var savedCover = savedGroup.GetProperty("children")[1];
        Assert.Equal("core/cover", savedCover.GetProperty("type").GetString());
        var coverAttrs = savedCover.GetProperty("attrs");
        Assert.Equal(50, coverAttrs.GetProperty("dimRatio").GetInt32());
        Assert.Equal("bottom right", coverAttrs.GetProperty("contentPosition").GetString());
        Assert.Equal(0.2, coverAttrs.GetProperty("focalPoint").GetProperty("x").GetDouble());
        Assert.Equal("100vh", coverAttrs.GetProperty("minHeight").GetString());
        Assert.Equal("all", coverAttrs.GetProperty("templateLock").GetString());
        Assert.Equal("封面子正文", Assert.Single(savedCover.GetProperty("children").EnumerateArray()).GetProperty("attrs").GetProperty("text").GetString());

        // 作者可以移除带锁的容器及其内部区块，订阅者缺少内容编辑权限。
        var path = $"/api/v1/content/post/{saved.GetProperty("id").GetInt64()}";
        var persisted = await ApiClient.GetAsync(site, path, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, persisted.StatusCode);
        Assert.Equal(Compact(savedCover), Compact(ApiClient.Json(persisted).GetProperty("body").GetProperty("blocks")[0].GetProperty("children")[1]));
        var cleared = new { body = new { v = 1, blocks = Array.Empty<object>() } };
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", path, cleared, users.Subscriber, cancellationToken: Ct)).StatusCode);
        var updated = await ApiClient.SendAsync(site, "PUT", path, cleared, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
        var read = await ApiClient.GetAsync(site, path, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, read.StatusCode);
        Assert.Empty(ApiClient.Json(read).GetProperty("body").GetProperty("blocks").EnumerateArray());
    }

    private static string Compact(JsonElement element) => JsonSerializer.Serialize(element, Canonical);

    /// <summary>自定义路由必须仍可读取页面正文与插件字段。</summary>
    private class FullContentRouter(IPermalinkRouter inner) : IPermalinkRouter
    {
        public int FullContentCalls { get; private set; }
        public string? PermalinkFor(Content content)
        {
            Assert.Equal(BlockTree.FromText("正文：" + content.Title), content.Body);
            Assert.Equal(content.Title, content.Fields["link_hint"].GetString());
            FullContentCalls++;
            return inner.PermalinkFor(content);
        }
        public string? PermalinkFor(string type, string slug) => inner.PermalinkFor(type, slug);
        public RouteValues Match(PathString path, IQueryCollection? query = null) => inner.Match(path, query);
        public string? ArchiveFor(string type, int page = 1) => inner.ArchiveFor(type, page);
        public string? TermArchiveFor(string taxonomy, string slug, int page = 1) => inner.TermArchiveFor(taxonomy, slug, page);
        public string AuthorArchiveFor(string slug, int page = 1) => inner.AuthorArchiveFor(slug, page);
        public string DateArchiveFor(DateArchive date, int page = 1) => inner.DateArchiveFor(date, page);
        public string FrontPage(int page = 1) => inner.FrontPage(page);
    }

    /// <summary>声明能力接口但否认页面精简链接的路由同样取得完整内容。</summary>
    private sealed class DecliningSlugRouter(IPermalinkRouter inner) : FullContentRouter(inner), ISlugPermalinkRouter
    {
        public bool CanLinkBySlug(string type) => false;
    }

    /// <summary>明确支持精简链接时，页面列表无需把完整内容交给路由。</summary>
    private sealed class SlugRouter(IPermalinkRouter inner) : FullContentRouter(inner), ISlugPermalinkRouter
    {
        public bool CanLinkBySlug(string type) => type == "page";
    }
}

/// <summary>为页面列表场景声明需要交给自定义路由的真实持久字段。</summary>
public sealed class PageListFieldsPlugin : Plugin
{
    public override void Configure(IShellBuilder shell) =>
        shell.ContentTypes.Modify("page", static type => type.Fields(static fields => fields.Text("link_hint", "链接提示")));
}
