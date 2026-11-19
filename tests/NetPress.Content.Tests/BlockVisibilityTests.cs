using System.Security.Claims;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Hooks;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Themes;

namespace NetPress.Contents.Tests;

/// <summary>一个站点串联区块可见性的存储、复制、修订、迁移、钩子、前台、预览、缓存资源与查询摘要。</summary>
public sealed class BlockVisibilityTests
{
    private const string CachedType = "tests/visibility-cached";
    private const string DisabledType = "tests/visibility-disabled";
    private const string ProbeType = "tests/visibility-probe";
    private const string HookType = "tests/visibility-hook";
    private const string ResponsiveCss = "@media(width <= 480px){.np-block-hidden-mobile{display:none!important}}"
        + "@media(480px < width <= 782px){.np-block-hidden-tablet{display:none!important}}"
        + "@media(width > 782px){.np-block-hidden-desktop{display:none!important}}";

    private static readonly BlockDefinition[] ManifestDefinitions =
    [
        BlockManifestReader.Read("""{"name":"tests/visibility-default","title":"缺省可见性"}""", null),
        BlockManifestReader.Read("""{"name":"tests/visibility-empty","title":"空能力","supports":{}}""", null),
        BlockManifestReader.Read("""{"name":"tests/visibility-enabled","title":"显式开启","supports":{"visibility":true}}""", null),
        BlockManifestReader.Read("""{"name":"tests/visibility-disabled","title":"显式关闭","supports":{"visibility":false}}""", null)
            with { Content = BlockContent.Blocks(), Render = BlockRender.With<ProbeRenderer>() },
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 可见性完整往返且前台预览缓存样式与摘要遵守契约()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(VisibilityPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var renderer = site.Services.GetRequiredService<IBlockRenderer>();
        var registry = site.Services.GetRequiredService<IBlockRegistry>();

        // 默认能力、清单显式开关与 REST 支持属性一致。
        Assert.True(new BlockSupports().Visibility);
        Assert.True(BlockSupports.None.Visibility);
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", users.Admin)).GetProperty("items");
        foreach (var definition in ManifestDefinitions)
        {
            var expected = definition.Name != DisabledType;
            Assert.Equal(expected, definition.Supports.Visibility);
            Assert.Equal(expected, registry.Find(definition.Name)!.Supports.Visibility);
            var exported = Assert.Single(definitions.EnumerateArray(), item => item.GetProperty("name").GetString() == definition.Name);
            Assert.Equal(expected, exported.GetProperty("supports").GetProperty("visibility").GetBoolean());
        }

        // 旧文档继续省略字段，新增 JSON 对象保留插件扩展键及未知设备。
        var legacy = BlockTree.Parse("""{"v":1,"blocks":[{"id":"legacy","type":"core/paragraph","attrs":{"text":"旧正文"}}]}""");
        Assert.Null(Assert.Single(legacy.Blocks).Visibility);
        Assert.Equal("<p>旧正文</p>\n", (await renderer.RenderAsync(legacy, cancellationToken: Ct)).Value);
        var created = await RequestAsync(site, "POST", "/api/v1/content/post", users.Admin,
            new { title = "可见性往返", slug = "block-visibility", status = "published", body = legacy }, StatusCodes.Status201Created);
        Assert.False(created.GetProperty("body").GetProperty("blocks")[0].TryGetProperty("visibility", out _));
        var id = created.GetProperty("id").GetInt64();
        var path = $"/api/v1/content/post/{id}";
        Assert.False((await RequestAsync(site, "GET", path, users.Admin)).GetProperty("body").GetProperty("blocks")[0].TryGetProperty("visibility", out _));

        var dirty = BlockTree.Parse($$$$"""
            {"v":1,"blocks":[
              {"id":"omitted","type":"core/group","visibility":false,"children":[
                {"id":"secret","type":"core/paragraph","visibility":{"viewport":{"mobile":false},"future":{"keep":[1,true,"额外值"]}},"attrs":{"text":"<b>省略子树文字</b><script>dirty()</script>"}}
              ]},
              {"id":"partial","type":"core/paragraph","visibility":{"viewport":{"desktop":false,"tablet":false,"mobile":false,"watch":false},"future":{"keep":[1,true,"额外值"]}},"attrs":{"text":"<strong>设备隐藏正文</strong><script>dirty()</script>"}},
              {"id":"list","type":"core/list","visibility":{"viewport":{"tablet":false},"extra":"列表扩展"},"attrs":{"items":["<em>列表正文</em><script>dirty()</script>"]}},
              {"id":"disabled-false","type":"{{{{DisabledType}}}}","visibility":false,"attrs":{"text":"关闭控件仍省略"}},
              {"id":"disabled-partial","type":"{{{{DisabledType}}}}","visibility":{"viewport":{"mobile":false},"extra":"禁用后保留"},"attrs":{"text":"关闭控件设备设置无效"}},
              {"id":"unknown","type":"tests/visibility-unknown","visibility":false,"attrs":{"text":"未知数据"}}
            ]}
            """);
        var originalJson = dirty.ToJson();
        var clean = site.Services.GetRequiredService<IBlockSanitizer>().Sanitize(dirty, new SanitizeContext(AllowUnfilteredHtml: false));
        Assert.NotSame(dirty, clean);
        Assert.NotSame(dirty.Blocks[0], clean.Blocks[0]);
        Assert.NotSame(dirty.Blocks[0].Children[0], clean.Blocks[0].Children[0]);
        Assert.NotSame(dirty.Blocks[2], clean.Blocks[2]);
        for (var index = 0; index < dirty.Blocks.Count; index++)
        {
            AssertVisibility(dirty.Blocks[index], clean.Blocks[index]);
        }

        AssertVisibility(dirty.Blocks[0].Children[0], clean.Blocks[0].Children[0]);
        Assert.Equal("<b>省略子树文字</b>", clean.Blocks[0].Children[0].GetString("text"));
        Assert.Equal("<strong>设备隐藏正文</strong>", clean.Blocks[1].GetString("text"));
        Assert.Equal("<em>列表正文</em>", Assert.Single(clean.Blocks[2].Children).GetString("text"));
        Assert.False(clean.Blocks[2].Attrs!.Value.TryGetProperty("items", out _));
        Assert.Equal(originalJson, dirty.ToJson());
        Assert.Equal(clean.ToJson(), BlockTree.Parse(clean.ToJson()).ToJson());

        // REST、SDK 保存、新作用域读取和修订都保留整棵树的可见性。
        AssertBody(clean, await RequestAsync(site, "PUT", path, users.Admin, new { body = dirty }));
        long revisionId;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var content = await store.GetAsync(id, Ct);
            Assert.NotNull(content);
            Assert.Equal(clean.ToJson(), content.Body.ToJson());
            var saved = await store.SaveAsync(content.ToDraft() with { Title = "再次保存可见性", Body = dirty }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            Assert.Equal(clean.ToJson(), saved.Content!.Body.ToJson());
            var revision = (await store.RevisionsAsync(id, cancellationToken: Ct))[0];
            revisionId = revision.Id;
            Assert.Equal(clean.ToJson(), revision.Body.ToJson());
        }

        AssertBody(clean, await RequestAsync(site, "GET", path, users.Admin));
        AssertBody(clean, await RequestAsync(site, "GET", $"{path}/revisions/{revisionId}", users.Admin));
        var changed = BlockTree.Parse(clean.ToJson());
        changed.Blocks[0].Visibility = null;
        changed.Blocks[1].Visibility = JsonSerializer.SerializeToElement(false);
        AssertBody(changed, await RequestAsync(site, "PUT", path, users.Admin, new { body = changed }));
        AssertBody(clean, await RequestAsync(site, "POST", $"{path}/revisions/{revisionId}/restore", users.Admin));
        AssertBody(clean, await RequestAsync(site, "GET", path, users.Admin));

        // 模拟编辑器 duplicate 提交的副本及新 ID，验证服务端存取边界。
        var copy = BlockTree.Parse(clean.ToJson());
        foreach (var block in copy.Flatten())
        {
            block.Id = "copy-" + block.Id;
        }

        var duplicated = new BlockTree { Blocks = [.. clean.Blocks, .. copy.Blocks] };
        AssertBody(duplicated, await RequestAsync(site, "PUT", path, users.Admin, new { body = duplicated }));
        AssertBody(duplicated, await RequestAsync(site, "GET", path, users.Admin));
        AssertBody(clean, await RequestAsync(site, "PUT", path, users.Admin, new { body = clean }));

        // 完全省略跳过整棵已注册子树的绑定、属性、接管、渲染器和渲染后钩子。
        foreach (var type in new[] { CachedType, DisabledType })
        {
            var omitted = new Block
            {
                Type = type,
                Visibility = JsonSerializer.SerializeToElement(false),
                Attrs = JsonSerializer.SerializeToElement(new { text = "恢复父内容" }),
                Bindings = new Dictionary<string, BlockBinding> { ["text"] = new() { Source = ProbeType } },
                Children = [new Block { Type = ProbeType, Attrs = JsonSerializer.SerializeToElement(new { text = "恢复子内容" }) }],
            };
            var before = VisibilityPlugin.Calls;
            Assert.Equal("", (await renderer.RenderBlockAsync(omitted, cancellationToken: Ct)).Html.Value);
            Assert.Equal(before, VisibilityPlugin.Calls);
            var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { block = omitted });
            using var document = new HtmlParser().ParseDocument(preview.GetProperty("html").GetString()!);
            Assert.True(document.Body!.FirstElementChild!.ClassList.Contains("np-block-omitted"));
            Assert.Contains("恢复父内容", document.Body.TextContent, StringComparison.Ordinal);
            Assert.Contains("恢复子内容", document.Body.TextContent, StringComparison.Ordinal);
            Assert.True(VisibilityPlugin.Calls > before);
            Assert.Empty(document.QuerySelectorAll("style, link"));
        }

        var unknown = clean.Blocks[5];
        Assert.Equal("", (await renderer.RenderBlockAsync(unknown, cancellationToken: Ct)).Html.Value);
        Assert.Equal("<aside>未知类型原路径</aside>", (await renderer.RenderBlockAsync(unknown, new BlockRenderOptions { Preview = true }, Ct)).Html.Value);
        var unknownPreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { block = unknown });
        Assert.Equal("<aside>未知类型原路径</aside>", unknownPreview.GetProperty("html").GetString());
        var safePreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { block = unknown, safeHtml = true });
        Assert.Equal("未知类型原路径", safePreview.GetProperty("html").GetString());

        // 迁移和钩子插子块都复制父区块；缓存按完整 visibility 区分且不修改原树。
        var versioned = new Block
        {
            Type = CachedType,
            Visibility = clean.Blocks[1].Visibility,
            Attrs = JsonSerializer.SerializeToElement(new { oldText = "迁移正文" }),
            Children = [BlockTree.Paragraph("原有子块")],
        };
        var migrated = BlockSchema.Migrate(registry.Find(CachedType)!, versioned);
        Assert.NotSame(versioned, migrated);
        AssertVisibility(versioned, migrated);
        Assert.Equal(2, migrated.Version);
        Assert.Equal("迁移正文", migrated.GetString("text"));
        Assert.Same(versioned.Children, migrated.Children);
        Assert.Same(migrated, BlockSchema.Migrate(registry.Find(CachedType)!, migrated));
        var stamped = BlockSchema.Migrate(new BlockDefinition { Name = CachedType, Title = "只升级版本", Version = 3 }, versioned);
        AssertVisibility(versioned, stamped);
        Assert.Equal(3, stamped.Version);

        var renders = CachedRenderer.Renders;
        foreach (var visibility in new JsonElement?[]
        {
            null,
            JsonSerializer.SerializeToElement<object?>(null),
            JsonSerializer.SerializeToElement(new { viewport = new { desktop = false } }),
            JsonSerializer.SerializeToElement(new { viewport = new { desktop = false }, future = "额外键也进入缓存" }),
            JsonSerializer.SerializeToElement(new { viewport = new { tablet = false } }),
            JsonSerializer.SerializeToElement(new { viewport = new { mobile = false } }),
            clean.Blocks[1].Visibility,
            JsonSerializer.SerializeToElement(new { viewport = new { desktop = true, tablet = true, mobile = true }, extra = "保留" }),
        })
        {
            versioned.Visibility = visibility;
            var before = new BlockTree { Blocks = [versioned] }.ToJson();
            var html = (await renderer.RenderBlockAsync(versioned, cancellationToken: Ct)).Html.Value;
            Assert.Equal(++renders, CachedRenderer.Renders);
            Assert.Equal(html, (await renderer.RenderAsync(new BlockTree { Blocks = [versioned] }, cancellationToken: Ct)).Value);
            Assert.Equal(renders, CachedRenderer.Renders);
            Assert.Equal(before, new BlockTree { Blocks = [versioned] }.ToJson());
            using var document = new HtmlParser().ParseDocument(html);
            var root = document.Body!.FirstElementChild!;
            Assert.Equal("section", root.LocalName);
            Assert.True(root.ClassList.Contains("existing"));
            Assert.Equal(visibility?.GetRawText() ?? "null", root.GetAttribute("data-visibility"));
            Assert.Contains("迁移正文", root.TextContent, StringComparison.Ordinal);
            Assert.Contains("钩子子块", root.TextContent, StringComparison.Ordinal);
            Assert.Contains("原有子块", root.TextContent, StringComparison.Ordinal);
            Assert.Equal(2, document.Body.Children.Length);
            Assert.Equal("<aside>第二根</aside>", document.Body.LastElementChild!.OuterHtml);
            foreach (var viewport in new[] { "desktop", "tablet", "mobile" })
            {
                var hidden = visibility is { ValueKind: JsonValueKind.Object } value && value.GetProperty("viewport").TryGetProperty(viewport, out var setting)
                    && setting.ValueKind == JsonValueKind.False;
                Assert.Equal(hidden, root.ClassList.Contains("np-block-hidden-" + viewport));
            }
        }

        Assert.Null(versioned.Version);
        Assert.Equal("迁移正文", versioned.GetString("oldText"));
        var disabled = (await renderer.RenderBlockAsync(clean.Blocks[4], cancellationToken: Ct)).Html.Value;
        Assert.Contains("关闭控件设备设置无效", disabled, StringComparison.Ordinal);
        Assert.DoesNotContain("np-block-hidden-", disabled, StringComparison.Ordinal);

        // 实际前台的设备隐藏保留内容，三段默认断点 CSS 经请求队列仅输出一次。
        var page = await site.SendAsync("/block-visibility", Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.DoesNotContain("省略子树文字", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("关闭控件仍省略", page.Body, StringComparison.Ordinal);
        Assert.Contains("设备隐藏正文", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("未知类型原路径", page.Body, StringComparison.Ordinal);
        AssertVisibilityStyle(page.Body);

        // 只有缓存父容器的深层子块需要样式，第二个新请求命中父 HTML 缓存仍排 CSS。
        var cachedParent = new Block
        {
            Type = CachedType,
            Attrs = JsonSerializer.SerializeToElement(new { text = "缓存父容器" }),
            Children = [new Block { Type = "core/group", Children = [clean.Blocks[1]] }],
        };
        await RequestAsync(site, "PUT", path, users.Admin, new { body = new BlockTree { Blocks = [cachedParent] } });
        renders = CachedRenderer.Renders;
        var cold = await site.SendAsync("/block-visibility", Ct);
        Assert.Equal(StatusCodes.Status200OK, cold.StatusCode);
        Assert.Equal(renders + 1, CachedRenderer.Renders);
        AssertVisibilityStyle(cold.Body);
        var calls = VisibilityPlugin.Calls;
        var warm = await site.SendAsync("/block-visibility", Ct);
        Assert.Equal(StatusCodes.Status200OK, warm.StatusCode);
        Assert.Equal(renders + 1, CachedRenderer.Renders);
        Assert.True(VisibilityPlugin.Calls > calls);
        AssertVisibilityStyle(warm.Body);
        Assert.Contains("np-block-hidden-mobile", warm.Body, StringComparison.Ordinal);
        Assert.Contains("设备隐藏正文", warm.Body, StringComparison.Ordinal);

        // 子树可见性变化必须使父缓存失效，完全省略后页面不再输出响应式样式。
        cachedParent.Children[0].Children[0].Visibility = JsonSerializer.SerializeToElement(false);
        await RequestAsync(site, "PUT", path, users.Admin, new { body = new BlockTree { Blocks = [cachedParent] } });
        var hiddenChild = await site.SendAsync("/block-visibility", Ct);
        Assert.Equal(StatusCodes.Status200OK, hiddenChild.StatusCode);
        Assert.Equal(renders + 2, CachedRenderer.Renders);
        Assert.DoesNotContain("设备隐藏正文", hiddenChild.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ResponsiveCss, hiddenChild.Body, StringComparison.Ordinal);

        // 关闭能力的设备隐藏在前台和预览都无效，也不独自触发 CSS 入队。
        var disabledPreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { block = clean.Blocks[4] });
        Assert.Equal(disabled, disabledPreview.GetProperty("html").GetString());
        await RequestAsync(site, "PUT", path, users.Admin, new { body = new BlockTree { Blocks = [clean.Blocks[4]] } });
        var disabledPage = await site.SendAsync("/block-visibility", Ct);
        Assert.Equal(StatusCodes.Status200OK, disabledPage.StatusCode);
        Assert.Contains("关闭控件设备设置无效", disabledPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("np-block-hidden-", disabledPage.Body, StringComparison.Ordinal);

        // 查询循环自动摘要包含设备隐藏文字，跳过完全省略的父子树；全文省略得到空摘要。
        var excerptTree = BlockTree.Parse(originalJson);
        await RequestAsync(site, "PUT", path, users.Admin, new { body = excerptTree });
        await using (var scope = site.CreateScope())
        {
            var templates = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            const string query = """{"v":1,"blocks":[{"type":"core/query","children":[{"type":"core/post-template","children":[{"type":"core/post-title"},{"type":"core/post-excerpt","attrs":{"length":1000}}]}]}]}""";
            var saved = await templates.SaveAsync("aurora", "templates/index.liquid", "{% layout 'base' %}{% blocks '" + query + "' %}", Ct);
            Assert.False(saved.Vetoed);
        }

        var home = await site.SendAsync("/", Ct);
        Assert.Equal(StatusCodes.Status200OK, home.StatusCode);
        using (var document = new HtmlParser().ParseDocument(home.Body))
        {
            var excerpt = Assert.Single(document.QuerySelectorAll(".np-post-excerpt__excerpt")).TextContent;
            Assert.Contains("设备隐藏正文", excerpt, StringComparison.Ordinal);
            Assert.DoesNotContain("省略子树文字", excerpt, StringComparison.Ordinal);
            Assert.DoesNotContain("关闭控件仍省略", excerpt, StringComparison.Ordinal);
        }

        await RequestAsync(site, "PUT", path, users.Admin, new { body = new BlockTree { Blocks = [excerptTree.Blocks[0], excerptTree.Blocks[3]] } });
        var emptyPage = await site.SendAsync("/block-visibility", Ct);
        Assert.Equal(StatusCodes.Status200OK, emptyPage.StatusCode);
        Assert.DoesNotContain("省略子树文字", emptyPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ResponsiveCss, emptyPage.Body, StringComparison.Ordinal);
        var emptyHome = await site.SendAsync("/", Ct);
        Assert.Equal(StatusCodes.Status200OK, emptyHome.StatusCode);
        using var emptyDocument = new HtmlParser().ParseDocument(emptyHome.Body);
        Assert.Single(emptyDocument.QuerySelectorAll(".np-post-title"));
        Assert.Empty(emptyDocument.QuerySelectorAll(".np-post-excerpt"));
        Assert.DoesNotContain("省略子树文字", emptyHome.Body, StringComparison.Ordinal);
    }

    private static void AssertVisibility(Block expected, Block actual) =>
        Assert.Equal(expected.Visibility?.GetRawText(), actual.Visibility?.GetRawText());

    private static void AssertBody(BlockTree expected, JsonElement response) =>
        Assert.Equal(expected.ToJson(), BlockTree.Parse(response.GetProperty("body").GetRawText()).ToJson());

    private static void AssertVisibilityStyle(string html)
    {
        using var document = new HtmlParser().ParseDocument(html);
        var style = Assert.Single(document.QuerySelectorAll("head style"), static element => element.TextContent.Contains(".np-block-hidden-", StringComparison.Ordinal));
        Assert.Equal(ResponsiveCss, style.TextContent);
        Assert.False(string.IsNullOrEmpty(style.GetAttribute("nonce")));
    }

    private static async Task<JsonElement> RequestAsync(TestSite site, string method, string path, ClaimsPrincipal user, object? body = null, int status = StatusCodes.Status200OK)
    {
        var response = await ApiClient.SendAsync(site, method, path, body, user, cancellationToken: Ct);
        Assert.True(response.StatusCode == status, $"{method} {path} 应为 {status}，实际 {response.StatusCode}：{response.Body}");
        return ApiClient.Json(response);
    }

    /// <summary>只通过 SDK 注册清单、迁移、缓存、可观察子块、绑定和渲染管线钩子。</summary>
    public sealed class VisibilityPlugin : Plugin
    {
        private static int _calls;

        /// <summary>绑定、管线钩子与探针渲染器的合计调用次数。</summary>
        public static int Calls => Volatile.Read(ref _calls);

        internal static void Record() => Interlocked.Increment(ref _calls);

        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            foreach (var definition in ManifestDefinitions)
            {
                shell.Blocks.Add(definition);
            }

            shell.Blocks.Add(CachedType, block => block.Title("可见性缓存").Version(2)
                .Attribute(BlockAttributeDefinition.Text("text", "正文"))
                .Content(BlockContent.Blocks()).Cache(new BlockCache())
                .Migrate(static (attrs, _) =>
                {
                    attrs["text"] ??= attrs["oldText"]?.GetValue<string>();
                    attrs.Remove("oldText");
                    return attrs;
                }).RenderWith<CachedRenderer>());
            shell.Blocks.Add(ProbeType, block => block.Title("可见性探针")
                .Attribute(BlockAttributeDefinition.Text("text", "正文")).RenderWith<ProbeRenderer>());
            shell.Blocks.Add(HookType, block => block.Title("可见性钩子子块")
                .Hook(CachedType, BlockHookPosition.FirstChild).RenderWith<ProbeRenderer>());
            shell.Bindings.Add(new BlockBindingSource
            {
                Name = ProbeType,
                Label = "可见性绑定探针",
                GetValue = static _ =>
                {
                    Record();
                    return ValueTask.FromResult<BlockBindingValue?>(null);
                },
            });
            foreach (var type in new[] { CachedType, DisabledType, ProbeType, HookType })
            {
                shell.Hooks.FilterAsync(BlockHooks.Attributes.For(type), static (attrs, _, _) =>
                {
                    Record();
                    return ValueTask.FromResult(attrs);
                }, id: "visibility-attrs-" + type);
                shell.Hooks.Takeover(BlockHooks.Takeover.For(type), static (_, _) =>
                {
                    Record();
                    return ValueTask.FromResult(Takeover.Unhandled<Html>());
                }, id: "visibility-takeover-" + type);
                shell.Hooks.Filter(BlockHooks.Rendered.For(type), static (html, _) =>
                {
                    Record();
                    return html;
                }, id: "visibility-rendered-" + type);
            }

            shell.Hooks.Filter(BlockHooks.Unknown, static (_, _) => new Html("<aside>未知类型原路径</aside>"), id: "visibility-unknown");
        }
    }

    /// <summary>输出两个根元素并暴露收到的可见性，记录缓存是否真正命中。</summary>
    public sealed class CachedRenderer : BlockRenderer
    {
        private static int _renders;

        /// <summary>实际渲染次数。</summary>
        public static int Renders => Volatile.Read(ref _renders);

        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            Interlocked.Increment(ref _renders);
            VisibilityPlugin.Record();
            return ValueTask.FromResult(new Html($"<section class=\"existing\" data-visibility=\"{Html.Escape(context.Block.Visibility?.GetRawText() ?? "null")}\">{Html.Escape(context.Block.GetString("text") ?? "")}{context.ChildrenHtml.Value}</section><aside>第二根</aside>"));
        }
    }

    /// <summary>用于证明省略子树不执行渲染，预览仍能恢复内容。</summary>
    public sealed class ProbeRenderer : BlockRenderer
    {
        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            VisibilityPlugin.Record();
            return ValueTask.FromResult(new Html($"<div>{Html.Escape(context.Block.GetString("text") ?? "钩子子块")}{context.ChildrenHtml.Value}</div>"));
        }
    }
}
