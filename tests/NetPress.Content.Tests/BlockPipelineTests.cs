using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using EventsSample = NetPress.Samples.Events.EventsPlugin;

namespace NetPress.Contents.Tests;

/// <summary>渲染管线测试用的插件：几个自定义区块（缓存、上下文、包装）与四个钩子。</summary>
public sealed class PipelinePlugin : Plugin
{
    private static int _cachedRenders;

    /// <summary>缓存区块的渲染器被调用的次数。</summary>
    public static int CachedRenders
    {
        get => Volatile.Read(ref _cachedRenders);
        set => Volatile.Write(ref _cachedRenders, value);
    }

    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 带缓存声明的区块：按属性变化，标签 content:{attrs.target}
        shell.Blocks.Add("acme/cached", b => b
            .Title("缓存块")
            .Attribute(BlockAttributeDefinition.WholeNumber("target", "目标", 0))
            .Cache(new BlockCache { Vary = ["attrs"], Tags = ["content:{attrs.target}"] })
            .RenderWith<CachedBlock>());

        // 父子：父区块把 contentId 下传
        shell.Blocks.Add("acme/loop", b => b
            .Title("循环")
            .Attribute(BlockAttributeDefinition.WholeNumber("contentId", "内容", 0))
            .Content(BlockContent.Blocks())
            .ProvidesContext("contentId")
            .RenderWith<LoopBlock>());
        shell.Blocks.Add("acme/title", b => b.Title("标题").UsesContext("contentId").RenderWith<TitleBlock>());

        // supports 包装：渲染器把 Wrapper 放到根元素上。前台样式表与交互模块（管线第七步：区块出现在页面上才排队）
        shell.Blocks.Add("acme/boxed", b => b
            .Title("框")
            .Supports(new BlockSupports { Align = ["wide", "full"], BackgroundColor = true, TextColor = true, Padding = true, Margin = ["top"], Anchor = true })
            .Assets("box.css", "box.js")
            .RenderWith<BoxedBlock>());
        shell.Registry<IBlockStyleRegistry>().AddStyle("acme/boxed", "rounded", "圆角");

        // 钩子：属性、接管、渲染后、未知
        shell.Hooks.FilterAsync(BlockHooks.Attributes.For("core/paragraph"), static (attrs, _, _) =>
        {
            attrs["text"] = (attrs["text"]?.GetValue<string>() ?? "") + "（经属性钩子）";
            return ValueTask.FromResult(attrs);
        }, id: "pipeline-attrs");
        shell.Hooks.Takeover(BlockHooks.Takeover.For("core/separator"), static (_, _) => ValueTask.FromResult(Takeover.Handled(new Html("<hr class=\"taken\">\n"))), id: "pipeline-takeover");
        shell.Hooks.Filter(BlockHooks.Rendered.For("core/heading"), static (html, args) => new Html(html.Value.TrimEnd('\n') + $"<!-- {args.Block.Id} -->\n"), id: "pipeline-rendered");
        shell.Hooks.Filter(BlockHooks.Unknown, static (_, args) => new Html($"<div class=\"unknown\">{Html.Escape(args.Block.Type)}</div>\n"), id: "pipeline-unknown");
    }

    /// <summary>缓存块的属性。</summary>
    /// <param name="Target">目标 ID。</param>
    public sealed record CachedAttrs(int Target);

    /// <summary>每次渲染计数，并加一个渲染器自己的标签。</summary>
    public sealed class CachedBlock : BlockRenderer<CachedAttrs>
    {
        public override ValueTask<Html> RenderAsync(BlockRenderContext<CachedAttrs> context)
        {
            ArgumentNullException.ThrowIfNull(context);
            Interlocked.Increment(ref _cachedRenders);
            context.AddCacheTag("extra:" + context.TypedAttrs.Target);
            return ValueTask.FromResult(new Html($"<p class=\"cached\">{context.TypedAttrs.Target}</p>\n"));
        }
    }

    /// <summary>父区块：只包一层。</summary>
    public sealed class LoopBlock : BlockRenderer
    {
        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return ValueTask.FromResult(new Html($"<section>{context.ChildrenHtml.Value}</section>\n"));
        }
    }

    /// <summary>子区块：输出父区块下传的 contentId。</summary>
    public sealed class TitleBlock : BlockRenderer
    {
        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return ValueTask.FromResult(new Html($"<h3>{context.Context.GetValueOrDefault("contentId") ?? "无"}</h3>"));
        }
    }

    /// <summary>把包装属性放到根元素上。</summary>
    public sealed class BoxedBlock : BlockRenderer
    {
        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return ValueTask.FromResult(new Html($"<div{context.Wrapper("acme-box")}>框</div>\n"));
        }
    }
}

/// <summary>渲染管线（38 第 3 周）：钩子、supports 包装、区块级缓存与标签、上下文下传、单块渲染。</summary>
public sealed class BlockPipelineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 四个钩子各在自己的那一步起作用()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(PipelinePlugin)], cancellationToken: Ct);
        var renderer = site.Services.GetRequiredService<IBlockRenderer>();
        var tree = BlockTree.Parse("""
            { "v": 1, "blocks": [
              { "id": "p1", "type": "core/paragraph", "attrs": { "text": "你好" } },
              { "id": "s1", "type": "core/separator" },
              { "id": "h1", "type": "core/heading", "attrs": { "text": "题", "level": 2 } },
              { "id": "u1", "type": "acme/nope" }
            ] }
            """);

        var html = (await renderer.RenderAsync(tree, cancellationToken: Ct)).Value;
        Assert.Contains("<p>你好（经属性钩子）</p>", html, StringComparison.Ordinal);
        Assert.Contains("<hr class=\"taken\">", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<hr>", html, StringComparison.Ordinal);
        Assert.Contains("<h2>题</h2><!-- h1 -->", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"unknown\">acme/nope</div>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task supports包装按声明与属性算出class与id()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(PipelinePlugin)], cancellationToken: Ct);
        var renderer = site.Services.GetRequiredService<IBlockRenderer>();
        var tree = BlockTree.Parse("""
            { "v": 1, "blocks": [
              { "id": "b1", "type": "acme/boxed", "attrs": { "align": "wide", "backgroundColor": "primary", "textColor": "base", "padding": "40", "marginTop": "20", "marginBottom": "20", "anchor": "top", "className": "x  y", "style": "rounded" } },
              { "id": "b2", "type": "acme/boxed", "attrs": { "align": "left", "backgroundColor": "bad value", "anchor": "1no", "style": "unregistered" } },
              { "id": "b3", "type": "acme/boxed" }
            ] }
            """);

        var html = (await renderer.RenderAsync(tree, cancellationToken: Ct)).Value;
        // 全部合法：顺序固定，marginBottom 没声明支持就不出
        var lines = html.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("<div class=\"acme-box alignwide has-background has-primary-background-color has-text-color has-base-color has-padding-40 has-margin-top-20 is-style-rounded x y\" id=\"top\">框</div>", lines[0]);
        // 不在声明里的对齐、带空格的槽名、数字开头的锚点、没登记的样式都被丢掉
        Assert.Equal("<div class=\"acme-box\">框</div>", lines[1]);
        Assert.Equal("<div class=\"acme-box\">框</div>", lines[2]);
    }

    [Fact]
    public async Task 声明了缓存的区块第二次不再渲染标签能让它失效预览不走缓存()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(PipelinePlugin)], cancellationToken: Ct);
        var renderer = site.Services.GetRequiredService<IBlockRenderer>();
        var cache = site.Services.GetRequiredService<IObjectCache>();
        PipelinePlugin.CachedRenders = 0;
        var block = new Block { Id = "c1", Type = "acme/cached", Attrs = JsonSerializer.SerializeToElement(new { target = 7 }) };
        var tree = new BlockTree { Blocks = [block] };

        Assert.Equal("<p class=\"cached\">7</p>\n", (await renderer.RenderAsync(tree, cancellationToken: Ct)).Value);
        Assert.Equal("<p class=\"cached\">7</p>\n", (await renderer.RenderAsync(tree, cancellationToken: Ct)).Value);
        Assert.Equal(1, PipelinePlugin.CachedRenders);

        // 属性变了是另一个键
        var other = new BlockTree { Blocks = [new Block { Id = "c1", Type = "acme/cached", Attrs = JsonSerializer.SerializeToElement(new { target = 8 }) }] };
        await renderer.RenderAsync(other, cancellationToken: Ct);
        Assert.Equal(2, PipelinePlugin.CachedRenders);

        // 单块渲染报告标签：定义声明的 + 渲染器加的
        var result = await renderer.RenderBlockAsync(block, cancellationToken: Ct);
        Assert.Equal(["block:acme/cached", "content:7", "extra:7"], result.CacheTags);
        Assert.Equal(2, PipelinePlugin.CachedRenders);

        // 按标签失效后重新渲染
        cache.RemoveByTag("content:7");
        await renderer.RenderAsync(tree, cancellationToken: Ct);
        Assert.Equal(3, PipelinePlugin.CachedRenders);

        // 预览不走缓存
        await renderer.RenderAsync(tree, new BlockRenderOptions { Preview = true }, Ct);
        await renderer.RenderAsync(tree, new BlockRenderOptions { Preview = true }, Ct);
        Assert.Equal(5, PipelinePlugin.CachedRenders);
    }

    [Fact]
    public async Task 父区块按providesContext把属性下传给子区块顶层上下文也下传()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(PipelinePlugin)], cancellationToken: Ct);
        var renderer = site.Services.GetRequiredService<IBlockRenderer>();
        var tree = BlockTree.Parse("""
            { "v": 1, "blocks": [
              { "id": "t0", "type": "acme/title" },
              { "id": "l1", "type": "acme/loop", "attrs": { "contentId": 42 }, "children": [ { "id": "t1", "type": "acme/title" } ] }
            ] }
            """);

        var plain = (await renderer.RenderAsync(tree, cancellationToken: Ct)).Value;
        Assert.StartsWith("<h3>无</h3>", plain, StringComparison.Ordinal);
        Assert.Contains("<section><h3>42</h3></section>", plain, StringComparison.Ordinal);

        var withTop = (await renderer.RenderAsync(tree, new BlockRenderOptions { Context = new Dictionary<string, object?> { ["contentId"] = 9L } }, Ct)).Value;
        Assert.StartsWith("<h3>9</h3>", withTop, StringComparison.Ordinal);
        Assert.Contains("<section><h3>42</h3></section>", withTop, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 区块的样式表与交互模块在区块出现时才排队同一页只排一次()
    {
        // 管线第七步：定义里写的是相对插件 wwwroot 的路径，Shell 构建期登记成 block.{区块名}.style / .view 两个句柄，
        // 渲染到这个区块时排进本次请求的队列；队列按句柄去重，所以一页上出现两次也只输出一条
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(PipelinePlugin)], cancellationToken: Ct);
        var version = TypePluginSource.Describe(typeof(PipelinePlugin)).Version.ToNormalizedString();
        await SeedAsync(site, "两个框", "boxes", """
            { "v": 1, "blocks": [ { "id": "b1", "type": "acme/boxed" }, { "id": "b2", "type": "acme/boxed" } ] }
            """);

        var page = (await site.SendAsync("/boxes", Ct)).Body;
        var link = $"<link rel=\"stylesheet\" id=\"block.acme.boxed.style-css\" href=\"/_plugins/netpress.tests.pipeline-plugin/{version}/box.css\">";
        Assert.Equal(1, Count(page, link));
        Assert.Contains($"\"block.acme.boxed.view\":\"/_plugins/netpress.tests.pipeline-plugin/{version}/box.js\"", page, StringComparison.Ordinal);
        Assert.Equal(1, Count(page, "<script type=\"module\" id=\"block.acme.boxed.view-js\""));

        // 页面上没有这个区块就一条都不排（首页列表只用摘要，正文一块都不渲染）
        var home = (await site.SendAsync("/", Ct)).Body;
        Assert.DoesNotContain("block.acme.boxed", home, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 区块资源与插件自己登记的同一个文件复用一个句柄预览不排队()
    {
        // Events 示例：插件自己登记了 events（只在活动单页排队），两个区块的 .Assets("events.css") 指的是同一个文件，
        // 所以不会再登记第二个句柄——文章页上的区块与活动单页上的钩子都只出一个 <link>
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsSample)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var version = TypePluginSource.Describe(typeof(EventsSample)).Version.ToNormalizedString();
        var link = $"<link rel=\"stylesheet\" id=\"events-css\" href=\"/_plugins/netpress.samples.events/{version}/events.css\">";
        await SeedAsync(site, "活动汇总", "events-digest", $$"""
            { "v": 1, "blocks": [
              { "id": "u1", "type": "{{EventsSample.Upcoming}}" },
              { "id": "u2", "type": "{{EventsSample.Upcoming}}", "attrs": { "count": 1 } }
            ] }
            """);

        // 文章页（不是活动单页，插件的排队钩子不开口）：样式表由区块排进来，一次
        var post = (await site.SendAsync("/events-digest", Ct)).Body;
        Assert.Equal(1, Count(post, link));
        Assert.DoesNotContain("block.netpress.samples.events", post, StringComparison.Ordinal);

        // 活动单页：插件的钩子与正文里的区块都排 events，句柄同一个，所以还是一条
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var saved = await store.SaveAsync(
                new ContentDraft(EventsSample.EventType)
                {
                    Title = "年会",
                    Slug = "annual",
                    Status = ContentStatus.Published,
                    Fields = FieldTypeTests.Fields(("starts_at", "\"2026-12-01T19:30:00Z\"")),
                    Body = BlockTree.Parse($$"""{ "v": 1, "blocks": [ { "id": "u3", "type": "{{EventsSample.Upcoming}}" } ] }"""),
                },
                Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        Assert.Equal(1, Count((await site.SendAsync("/events/annual", Ct)).Body, link));

        // 编辑器预览（POST /blocks/render 的 Preview）不排资源：响应里只有这块的 HTML，没有任何资源标记
        var preview = ApiClient.Json(await ApiClient.SendAsync(
            site,
            "POST",
            "/api/v1/blocks/render",
            new { block = new { type = EventsSample.Upcoming } },
            users.Admin,
            cancellationToken: Ct));
        var html = preview.GetProperty("html").GetString()!;
        Assert.DoesNotContain("<link", html, StringComparison.Ordinal);
        Assert.DoesNotContain("events.css", html, StringComparison.Ordinal);
    }

    [Fact]
    public void 属性钩子收到的是可写的JSON对象()
    {
        var node = JsonNode.Parse("""{ "text": "a" }""") as JsonObject;
        Assert.NotNull(node);
        node["text"] = "b";
        Assert.Equal("b", JsonSerializer.SerializeToElement(node).GetProperty("text").GetString());
    }

    /// <summary><paramref name="value"/> 在 <paramref name="text"/> 里出现几次。</summary>
    private static int Count(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    /// <summary>建一个站点标识，再发布一篇正文是给定区块树的文章（固定链接是 <c>/{slug}</c>）。</summary>
    private static async Task SeedAsync(NetPress.Testing.TestSite site, string title, string slug, string body)
    {
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("区块站", "https://example.test/", "zh-CN", "Asia/Shanghai", cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var saved = await store.SaveAsync(
            new ContentDraft("post") { Title = title, Slug = slug, Status = ContentStatus.Published, Body = BlockTree.Parse(body), Excerpt = "摘要" },
            Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
    }
}
