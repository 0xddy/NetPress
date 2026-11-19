using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Users;
using EventsSample = NetPress.Samples.Events.EventsPlugin;

namespace NetPress.Contents.Tests;

/// <summary>渲染管线测试用的插件：几个自定义区块（缓存、上下文、包装）与四个钩子。</summary>
public sealed class PipelinePlugin : Plugin
{
    private static int _cachedRenders;
    private static int _unknownCalls;
    private static int _bindingCalls;
    private static int _shortcodeCalls;

    /// <summary>专用导出探针实际执行次数，避免与其它测试并行运行时相互干扰。</summary>
    public static int ShortcodeCalls => Volatile.Read(ref _shortcodeCalls);

    /// <summary>未知区块钩子的调用次数，用于确认完全省略不执行子树。</summary>
    public static int UnknownCalls => Volatile.Read(ref _unknownCalls);

    /// <summary>绑定源的调用次数。</summary>
    public static int BindingCalls => Volatile.Read(ref _bindingCalls);

    /// <summary>缓存区块的渲染器被调用的次数。</summary>
    public static int CachedRenders
    {
        get => Volatile.Read(ref _cachedRenders);
        set => Volatile.Write(ref _cachedRenders, value);
    }

    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 构建期验证默认登记和显式替换；站点完成后再验证冻结边界。
        var shortcodes = shell.Registry<IShortcodeRegistry>();
        Assert.Equal(["wp_caption", "caption", "gallery", "playlist", "audio", "video", "embed"], shortcodes.All.Select(value => value.Tag));
        shortcodes.Add("np_replace", static (_, _, _, _, _) => ValueTask.FromResult(Html.Empty));
        Assert.Throws<InvalidOperationException>(() => shortcodes.Add("np_replace", static (_, _, _, _, _) => ValueTask.FromResult(Html.Empty)));
        Assert.True(shortcodes.Remove("np_replace"));
        shortcodes.Add("np_replace", static (_, _, _, _, _) => ValueTask.FromResult(new Html("替换")));
        Assert.True(shortcodes.Remove("np_replace"));
        shortcodes.Add("np_probe", static (tag, attrs, args, content, _) => ValueTask.FromResult(new Html("<span class=\"np-probe\">" + Html.Escape(JsonSerializer.Serialize(new { tag, attrs, args, content })) + "</span>")));
        shortcodes.Add("np_raw", static (_, _, _, content, _) => ValueTask.FromResult(new Html(Html.Escape(content ?? ""))));
        shortcodes.Add("np_emit", static (_, _, _, _, _) => ValueTask.FromResult(new Html("[np_scope]")));
        shortcodes.Add("np_scope", static (_, _, _, _, context) =>
        {
            var id = context.Context.GetValueOrDefault(BlockContextKeys.ContentId)?.ToString() ?? "无";
            context.AddCacheTag("probe:" + id);
            return ValueTask.FromResult(new Html("<b data-np-scope=\"" + Html.Escape(id) + "\">作用域</b>"));
        });
        shortcodes.Add("np_export_probe", static (_, _, _, _, _) =>
        {
            Interlocked.Increment(ref _shortcodeCalls);
            return ValueTask.FromResult(new Html("<b data-np-export=\"executed\">运行结果</b>"));
        });
        shortcodes.Add("np_recurse", static async (_, _, _, content, context) =>
            await context.Services.GetRequiredService<IShortcodeRuntime>().RenderAsync(content ?? "", context));
        shortcodes.Add("np_budget", static async (_, _, _, _, context) =>
            new Html("+" + (await context.Services.GetRequiredService<IShortcodeRuntime>().RenderAsync("[np_budget]", context)).Value));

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
        shell.Hooks.Filter(BlockHooks.Unknown, static (html, args) =>
        {
            Interlocked.Increment(ref _unknownCalls);
            if (args.Block.Id is "replacement" or "cleared")
                Assert.Contains("<p>钩子默认子内容（经属性钩子）</p>", html.Value, StringComparison.Ordinal);
            return args.Block.Type switch
            {
                "acme/fallback" => html,
                "acme/clear" => Html.Empty,
                _ => new Html($"<div class=\"unknown\">{Html.Escape(args.Block.Type)}</div>\n"),
            };
        }, id: "pipeline-unknown");
        shell.Bindings.Add(new BlockBindingSource
        {
            Name = "acme/fallback-binding",
            Label = "降级子块绑定",
            UsesContext = [BlockContextKeys.ContentId],
            GetValue = static input =>
            {
                Interlocked.Increment(ref _bindingCalls);
                var user = input.Services.GetRequiredService<ICurrentUser>();
                return ValueTask.FromResult<BlockBindingValue?>(BlockBindingValue.Text($"绑定|{input.ContentId}|{(user.IsAuthenticated ? "已登录" : "匿名")}"));
            },
        });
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
            return ValueTask.FromResult(new Html($"<p class=\"cached\">{context.TypedAttrs.Target}</p>\n" + (context.Block.GetString("text") ?? "")));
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

/// <summary>
/// 渲染管线（38 第 3 周），一个带 <see cref="PipelinePlugin"/> 的站点走完：四个钩子、supports 包装、上下文下传、区块级缓存与标签、单块渲染、
/// 区块资源在区块出现时才排队；另起一个 Events 示例站点看区块资源与插件自己登记的同一个文件复用一个句柄、预览不排队。
/// </summary>
public sealed class BlockPipelineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 钩子包装上下文缓存与区块资源排队()
    {
        // —— 步骤：属性钩子收到的是可写的 JSON 对象 ——
        var node = JsonNode.Parse("""{ "text": "a" }""") as JsonObject;
        Assert.NotNull(node);
        node["text"] = "b";
        Assert.Equal("b", JsonSerializer.SerializeToElement(node).GetProperty("text").GetString());

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(PipelinePlugin)], cancellationToken: Ct);
        var renderer = site.Services.GetRequiredService<IBlockRenderer>();

        // —— 步骤：四个钩子各在自己的那一步起作用 ——
        var hooked = BlockTree.Parse("""
            { "v": 1, "blocks": [
              { "id": "p1", "type": "core/paragraph", "attrs": { "text": "你好" } },
              { "id": "s1", "type": "core/separator" },
              { "id": "h1", "type": "core/heading", "attrs": { "text": "题", "level": 2 } },
              { "id": "u1", "type": "acme/nope" }
            ] }
            """);

        var html = (await renderer.RenderAsync(hooked, cancellationToken: Ct)).Value;
        Assert.Contains("<p>你好（经属性钩子）</p>", html, StringComparison.Ordinal);
        Assert.Contains("<hr class=\"taken\">", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<hr>", html, StringComparison.Ordinal);
        Assert.Contains("<h2>题</h2><!-- h1 -->", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"unknown\">acme/nope</div>", html, StringComparison.Ordinal);

        // —— 步骤：supports 包装按声明与属性算出 class 与 id ——
        var boxed = BlockTree.Parse("""
            { "v": 1, "blocks": [
              { "id": "b1", "type": "acme/boxed", "attrs": { "align": "wide", "backgroundColor": "primary", "textColor": "base", "padding": "40", "marginTop": "20", "marginBottom": "20", "anchor": "top", "className": "x  y", "style": "rounded" } },
              { "id": "b2", "type": "acme/boxed", "attrs": { "align": "left", "backgroundColor": "bad value", "anchor": "bad#anchor", "style": "unregistered" } },
              { "id": "b3", "type": "acme/boxed" }
            ] }
            """);

        var lines = (await renderer.RenderAsync(boxed, cancellationToken: Ct)).Value.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        // 全部合法：顺序固定，marginBottom 没声明支持就不出
        Assert.Equal("<div class=\"acme-box alignwide has-background has-primary-background-color has-text-color has-base-color has-padding-40 has-margin-top-20 is-style-rounded x y\" id=\"top\">框</div>", lines[0]);
        // 不在声明里的对齐、带空格的槽名、带片段分隔符的锚点、没登记的样式都被丢掉
        Assert.Equal("<div class=\"acme-box\">框</div>", lines[1]);
        Assert.Equal("<div class=\"acme-box\">框</div>", lines[2]);

        // —— 步骤：父区块按 providesContext 把属性下传给子区块，顶层上下文也下传 ——
        var nested = BlockTree.Parse("""
            { "v": 1, "blocks": [
              { "id": "t0", "type": "acme/title" },
              { "id": "l1", "type": "acme/loop", "attrs": { "contentId": 42 }, "children": [ { "id": "t1", "type": "acme/title" } ] }
            ] }
            """);

        var plain = (await renderer.RenderAsync(nested, cancellationToken: Ct)).Value;
        Assert.StartsWith("<h3>无</h3>", plain, StringComparison.Ordinal);
        Assert.Contains("<section><h3>42</h3></section>", plain, StringComparison.Ordinal);

        var withTop = (await renderer.RenderAsync(nested, new BlockRenderOptions { Context = new Dictionary<string, object?> { ["contentId"] = 9L } }, Ct)).Value;
        Assert.StartsWith("<h3>9</h3>", withTop, StringComparison.Ordinal);
        Assert.Contains("<section><h3>42</h3></section>", withTop, StringComparison.Ordinal);

        // —— 步骤：声明了缓存的区块第二次不再渲染，标签能让它失效，预览不走缓存 ——
        var cache = site.Services.GetRequiredService<IObjectCache>();
        PipelinePlugin.CachedRenders = 0;
        var block = new Block { Id = "c1", Type = "acme/cached", Attrs = JsonSerializer.SerializeToElement(new { target = 7 }) };
        var cached = new BlockTree { Blocks = [block] };

        Assert.Equal("<p class=\"cached\">7</p>\n", (await renderer.RenderAsync(cached, cancellationToken: Ct)).Value);
        Assert.Equal("<p class=\"cached\">7</p>\n", (await renderer.RenderAsync(cached, cancellationToken: Ct)).Value);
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
        await renderer.RenderAsync(cached, cancellationToken: Ct);
        Assert.Equal(3, PipelinePlugin.CachedRenders);

        // 预览不走缓存
        await renderer.RenderAsync(cached, new BlockRenderOptions { Preview = true }, Ct);
        await renderer.RenderAsync(cached, new BlockRenderOptions { Preview = true }, Ct);
        Assert.Equal(5, PipelinePlugin.CachedRenders);

        // 模板占位使用实际页面资源，缓存仍与访客请求隔离。
        cache.RemoveByTag("content:7");
        var templateExamples = new BlockRenderOptions { UseTemplateExamples = true };
        await renderer.RenderAsync(cached, templateExamples, Ct);
        await renderer.RenderAsync(cached, templateExamples, Ct);
        Assert.Equal(7, PipelinePlugin.CachedRenders);
        await renderer.RenderAsync(cached, cancellationToken: Ct);
        await renderer.RenderAsync(cached, cancellationToken: Ct);
        Assert.Equal(8, PipelinePlugin.CachedRenders);

        // —— 步骤：未知父块只传递上下文，子块仍经过绑定、属性钩子、样式、资源与缓存 ——
        var fallbackTree = BlockTree.Parse("""
            { "v": 1, "blocks": [
              { "id": "fallback-before", "type": "core/paragraph", "attrs": { "text": "降级前" } },
              { "id": "fallback-parent", "name": "停用插件的父块", "type": "acme/fallback", "attrs": { "html": "<script>unknownParentAttack()</script>", "contentId": 999, "future": [null, 7, true] }, "children": [
                { "id": "fallback-bound", "type": "core/paragraph", "attrs": { "text": "保存的原文" }, "bindings": { "text": { "source": "acme/fallback-binding" } } },
                { "id": "fallback-nested", "type": "acme/fallback", "children": [
                  { "id": "fallback-title", "type": "acme/title" },
                  { "id": "fallback-cached", "type": "acme/cached", "attrs": { "target": 99 } },
                  { "id": "fallback-layout", "type": "core/group", "children": [
                    { "id": "fallback-box", "type": "acme/boxed", "attrs": { "style": "rounded" } }
                  ] }
                ] }
              ] },
              { "id": "fallback-after", "type": "core/paragraph", "attrs": { "text": "降级后" } }
            ] }
            """);
        var originalFallback = fallbackTree.ToJson();
        var fallbackOptions = new BlockRenderOptions { Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = 42L } };
        var beforeFallbackRenders = PipelinePlugin.CachedRenders;
        var fallbackResult = await renderer.RenderBlockAsync(fallbackTree.Blocks[1], fallbackOptions, Ct);
        Assert.Contains("绑定|42|已登录（经属性钩子）", fallbackResult.Html.Value, StringComparison.Ordinal);
        Assert.Contains("<h3>42</h3>", fallbackResult.Html.Value, StringComparison.Ordinal);
        Assert.Contains("is-style-rounded", fallbackResult.Html.Value, StringComparison.Ordinal);
        Assert.Contains("np-layout-", fallbackResult.Html.Value, StringComparison.Ordinal);
        Assert.NotEmpty(fallbackResult.Styles);
        Assert.DoesNotContain("unknownParentAttack", fallbackResult.Html.Value, StringComparison.Ordinal);
        Assert.Equal(["block:acme/cached", "content:99", "extra:99"], fallbackResult.CacheTags);
        await renderer.RenderBlockAsync(fallbackTree.Blocks[1], fallbackOptions, Ct);
        Assert.Equal(beforeFallbackRenders + 1, PipelinePlugin.CachedRenders);
        cache.RemoveByTag("content:99");
        await renderer.RenderBlockAsync(fallbackTree.Blocks[1], fallbackOptions, Ct);
        Assert.Equal(beforeFallbackRenders + 2, PipelinePlugin.CachedRenders);

        // 替换与清空均收到正常渲染后的子内容，默认内容不会强行附加到钩子结果。
        foreach (var (id, type, expected) in new[] { ("replacement", "acme/nope", "<div class=\"unknown\">acme/nope</div>\n"), ("cleared", "acme/clear", "") })
        {
            var replace = new Block { Id = id, Type = type, Children = BlockTree.Parse("""{ "blocks": [{ "type": "core/paragraph", "attrs": { "text": "钩子默认子内容" } }] }""").Blocks };
            Assert.Equal(expected, (await renderer.RenderBlockAsync(replace, cancellationToken: Ct)).Html.Value);
        }

        // 完全省略发生在未知类型分派之前：子绑定、缓存渲染与未知钩子均不能执行；预览仍能恢复展示。
        var omitted = BlockTree.Parse(originalFallback).Blocks[1];
        omitted.Visibility = JsonSerializer.SerializeToElement(false);
        var callsBeforeOmitted = (PipelinePlugin.UnknownCalls, PipelinePlugin.BindingCalls, PipelinePlugin.CachedRenders);
        var omittedResult = await renderer.RenderBlockAsync(omitted, fallbackOptions, Ct);
        Assert.True(omittedResult.Html.IsEmpty);
        Assert.Empty(omittedResult.CacheTags);
        Assert.Equal(callsBeforeOmitted, (PipelinePlugin.UnknownCalls, PipelinePlugin.BindingCalls, PipelinePlugin.CachedRenders));
        var recoveredPreview = await renderer.RenderBlockAsync(omitted, fallbackOptions with { Preview = true }, Ct);
        Assert.Contains("绑定|42|已登录（经属性钩子）", recoveredPreview.Html.Value, StringComparison.Ordinal);
        Assert.True(PipelinePlugin.UnknownCalls > callsBeforeOmitted.UnknownCalls);
        Assert.Equal(callsBeforeOmitted.BindingCalls + 1, PipelinePlugin.BindingCalls);
        Assert.Equal(callsBeforeOmitted.CachedRenders + 1, PipelinePlugin.CachedRenders);
        Assert.Equal(originalFallback, fallbackTree.ToJson());

        // 使用同一对象缓存重登记父定义，已渲染的降级结果不能覆盖恢复后的正常渲染器。
        var restoredRegistry = new BlockRegistry();
        foreach (var definition in site.Services.GetRequiredService<IBlockRegistry>().All)
            restoredRegistry.Add(definition);
        var restoredRenderer = new CoreBlockRenderer(restoredRegistry, site.Services);
        var beforeRestore = (await restoredRenderer.RenderBlockAsync(fallbackTree.Blocks[1], fallbackOptions, Ct)).Html.Value;
        Assert.DoesNotContain("<section>", beforeRestore, StringComparison.Ordinal);
        restoredRegistry.Add("acme/fallback", b => b.Title("恢复后的插件父块")
            .Content(BlockContent.Blocks()).Cache(new BlockCache()).RenderWith<PipelinePlugin.LoopBlock>());
        var afterRestore = (await restoredRenderer.RenderBlockAsync(fallbackTree.Blocks[1], fallbackOptions, Ct)).Html.Value;
        Assert.StartsWith("<section>", afterRestore, StringComparison.Ordinal);
        Assert.Contains("绑定|42|已登录（经属性钩子）", afterRestore, StringComparison.Ordinal);

        // —— 步骤：区块的样式表与交互模块在区块出现时才排队，同一页只排一次 ——
        // 管线第七步：定义里写的是相对插件 wwwroot 的路径，Shell 构建期登记成 block.{区块名}.style / .view 两个句柄，
        // 渲染到这个区块时排进本次请求的队列；队列按句柄去重，所以一页上出现两次也只输出一条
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

        // 同站走真实保存、GET 重开、预览与匿名页面，未知父数据完整往返，绑定沿用当前请求身份。
        var users = await TestUsers.CreateAsync(site, Ct);
        var createdResponse = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post",
            new { title = "未知父块", slug = "unknown-parent", status = "published", body = fallbackTree }, users.Admin, cancellationToken: Ct);
        Assert.Equal(201, createdResponse.StatusCode);
        var created = ApiClient.Json(createdResponse);
        var contentId = created.GetProperty("id").GetInt64();
        var reopenedResponse = await ApiClient.SendAsync(site, "GET", $"/api/v1/content/post/{contentId}", user: users.Admin, cancellationToken: Ct);
        Assert.Equal(200, reopenedResponse.StatusCode);
        var reopened = ApiClient.Json(reopenedResponse);
        foreach (var response in new[] { created, reopened })
            Assert.Equal(originalFallback, BlockTree.Parse(response.GetProperty("body").GetRawText()).ToJson());
        await using (var scope = site.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(contentId, Ct);
            Assert.NotNull(stored);
            Assert.Equal(originalFallback, stored.Body.ToJson());
        }
        var previewResponse = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render",
            new { tree = fallbackTree, context = new { contentId } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, previewResponse.StatusCode);
        Assert.Contains($"绑定|{contentId}|已登录（经属性钩子）", ApiClient.Json(previewResponse).GetProperty("html").GetString()!, StringComparison.Ordinal);
        var publicPage = await site.SendAsync("/unknown-parent", Ct);
        Assert.Equal(200, publicPage.StatusCode);
        Assert.Contains($"绑定|{contentId}|匿名（经属性钩子）", publicPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("unknownParentAttack", publicPage.Body, StringComparison.Ordinal);
        Assert.Contains("is-style-rounded", publicPage.Body, StringComparison.Ordinal);
        Assert.Equal(1, Count(publicPage.Body, link));
        Assert.True(publicPage.Body.IndexOf("降级前", StringComparison.Ordinal) < publicPage.Body.IndexOf($"绑定|{contentId}|匿名", StringComparison.Ordinal));
        Assert.True(publicPage.Body.IndexOf("降级后", StringComparison.Ordinal) > publicPage.Body.IndexOf($"绑定|{contentId}|匿名", StringComparison.Ordinal));
        await VerifyShortcodesAsync(site);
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

    /// <summary>同站覆盖简码语法、末阶段执行、缓存与查询文章附件身份；只验证服务端语义与资源。</summary>
    private static async Task VerifyShortcodesAsync(NetPress.Testing.TestSite site)
    {
        var failures = new List<string>();
        async Task Check(string name, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                failures.Add(name + ": " + error);
            }
        }
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var runtime = services.GetRequiredService<IShortcodeRuntime>();
        var registry = services.GetRequiredService<IShortcodeRegistry>();
        var context = new BlockRenderContext(new Block { Type = "core/shortcode" }, new BlockDefinition { Name = "core/shortcode", Title = "简码" }, [], new Dictionary<string, object?>(), services, Ct);
        Task<string> Run(string text) => Render(text);
        async Task<string> Render(string text) => (await runtime.RenderAsync(text, context)).Value;
        static Block Shortcode(string text) => new() { Type = "core/shortcode", Attrs = JsonSerializer.SerializeToElement(new { text }) };
        static AngleSharp.Dom.IDocument Parse(string html) => new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);

        await Check("注册归属与冻结", () =>
        {
            Assert.Equal("netpress.tests.pipeline-plugin", registry.Find("np_probe")!.PluginId);
            Assert.Equal(7, registry.All.Count(value => !value.Tag.StartsWith("np_", StringComparison.Ordinal)));
            Assert.Throws<InvalidOperationException>(() => registry.Add("late", static (_, _, _, _, _) => ValueTask.FromResult(Html.Empty)));
            Assert.Throws<InvalidOperationException>(() => registry.Remove("gallery"));
            return Task.CompletedTask;
        });
        await Check("参数和原始包裹内容", async () =>
        {
            using var document = Parse(await Run("""[np_probe TITLE="双引号" Single='单引号' plain=中文 "位置 一" '位置二' tail path='C:\\目录' utf='\xe4\xb8\xad' broken='<bad']第一行""" + "\n[np_scope]<em>原文</em>[/np_probe]"));
            using var data = JsonDocument.Parse(document.QuerySelector(".np-probe")!.TextContent);
            var root = data.RootElement;
            Assert.Equal("np_probe", root.GetProperty("tag").GetString());
            var attrs = root.GetProperty("attrs");
            Assert.Equal("双引号", attrs.GetProperty("title").GetString());
            Assert.Equal("单引号", attrs.GetProperty("single").GetString());
            Assert.Equal("中文", attrs.GetProperty("plain").GetString());
            Assert.Equal("C:\\目录", attrs.GetProperty("path").GetString());
            Assert.Equal("中", attrs.GetProperty("utf").GetString());
            Assert.Equal("", attrs.GetProperty("broken").GetString());
            Assert.Equal(["位置 一", "位置二", "tail"], root.GetProperty("args").EnumerateArray().Select(value => value.GetString()));
            Assert.Contains("[np_scope]<em>原文</em>", root.GetProperty("content").GetString()!, StringComparison.Ordinal);
            Assert.Null(document.QuerySelector("[data-np-scope]"));
        });
        await Check("未知转义大小写和显式递归", async () =>
        {
            Assert.Equal("[unknown x='一']\n正文[/unknown] [NP_SCOPE] [np_scope]", await Run("[unknown x='一']\n正文[/unknown] [NP_SCOPE] [[np_scope]]"));
            Assert.Equal("[np_scope]", await Run("[np_emit]"));
            Assert.Equal("[np_scope]", await Run("[np_raw][np_scope][/np_raw]"));
            Assert.Contains("data-np-scope", await Run("[np_recurse][np_scope][/np_recurse]"), StringComparison.Ordinal);
            Assert.Equal(new string('+', 32) + "[np_budget]", await Run("[np_budget]"));
        });
        await Check("HTML边界", async () =>
        {
            var html = await Run("<!-- [np_scope] --><![CDATA[[np_scope]]]><a title='[np_emit]' href=\"https://example.org/?q=[np_emit]\">[np_scope]</a>");
            Assert.Contains("<!-- [np_scope] -->", html, StringComparison.Ordinal);
            Assert.Contains("<![CDATA[[np_scope]]]>", html, StringComparison.Ordinal);
            using var document = Parse(html);
            Assert.Equal("[np_scope]", document.QuerySelector("a")!.GetAttribute("title"));
            Assert.Equal("https://example.org/?q=[np_scope]", document.QuerySelector("a")!.GetAttribute("href"));
            Assert.Single(document.QuerySelectorAll("[data-np-scope]"));
            Assert.DoesNotContain('\u0001', html);
            Assert.DoesNotContain('\u0002', html);
            using var attributes = Parse(await Run("<a title='[np_probe x=plain]' href='[np_probe x=plain]'>链接</a>"));
            var link = attributes.QuerySelector("a")!;
            Assert.Contains("<span class=\"np-probe\">", link.GetAttribute("title")!, StringComparison.Ordinal);
            Assert.Null(attributes.QuerySelector("a .np-probe"));
            Assert.Equal(["title", "href"], link.Attributes.Select(attribute => attribute.Name));
            Assert.DoesNotContain("<span", link.GetAttribute("href")!, StringComparison.Ordinal);
        });
        await Check("文档末尾和缓存作用域", async () =>
        {
            var tree = new BlockTree { Blocks = [new Block { Type = "core/group", Children = [new Block { Type = "acme/cached", Attrs = JsonSerializer.SerializeToElement(new { target = 867, text = "[np_scope] [np_emit] [[np_scope]]" }) }, Shortcode("第一段\n\n第二段")] }] };
            var original = tree.ToJson();
            foreach (var id in new[] { 81L, 82L, 81L })
            {
                var options = new BlockRenderOptions { Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = id } };
                var result = await renderer.RenderDocumentAsync(tree, options, Ct);
                using var document = Parse(result.Html.Value);
                Assert.Equal(id.ToString(System.Globalization.CultureInfo.InvariantCulture), Assert.Single(document.QuerySelectorAll("[data-np-scope]")).GetAttribute("data-np-scope"));
                Assert.Contains("probe:" + id, result.CacheTags);
                Assert.Contains("[np_scope] [np_scope]", result.Html.Value, StringComparison.Ordinal);
                Assert.Contains("<p>第一段</p>", result.Html.Value, StringComparison.Ordinal);
                Assert.Contains("<p>第二段</p>", result.Html.Value, StringComparison.Ordinal);
                foreach (var disabled in new[] { options with { Preview = true }, options with { ProcessShortcodes = false } })
                {
                    var untouched = await renderer.RenderDocumentAsync(tree, disabled, Ct);
                    Assert.Contains("[np_emit] [[np_scope]]", untouched.Html.Value, StringComparison.Ordinal);
                    Assert.DoesNotContain("probe:" + id, untouched.CacheTags);
                }
            }
            Assert.Equal(original, tree.ToJson());
        });

        await Check("默认七标签及查询正文身份冷热一致", async () =>
        {
            const string literalGallery = "[gallery]";
            var store = services.GetRequiredService<IContentStore>();
            var library = services.GetRequiredService<IMediaLibrary>();
            var posts = new List<Content>();
            var attachments = new List<MediaItem>();
            var audioBytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "audio", "tone.mp3"), Ct);
            await Check("真实视频列表单播放器", async () =>
            {
                var videoBytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "video", "tiny.mp4"), Ct);
                var videoIds = new List<long>();
                for (var index = 0; index < 2; index++)
                {
                    using var stream = new MemoryStream(videoBytes);
                    var uploaded = await library.UploadAsync(new MediaUpload { FileName = "shortcode-video-" + index + ".mp4", Content = stream, Title = "视频" + index }, Ct);
                    Assert.False(uploaded.Vetoed, string.Join("；", uploaded.Messages));
                    videoIds.Add(uploaded.Item!.Id);
                }
                var html = (await renderer.RenderBlockAsync(Shortcode("[playlist type=video ids='" + string.Join(',', videoIds) + "']"), cancellationToken: Ct)).Html.Value;
                using var document = Parse(html);
                var playlist = Assert.Single(document.QuerySelectorAll(".wp-video-playlist"));
                Assert.Single(playlist.QuerySelectorAll("video"));
                Assert.Empty(playlist.QuerySelectorAll("audio"));
                using var data = JsonDocument.Parse(playlist.QuerySelector("script")!.TextContent);
                Assert.Equal("video", data.RootElement.GetProperty("type").GetString());
                Assert.Equal(2, data.RootElement.GetProperty("tracks").GetArrayLength());
            });
            foreach (var index in new[] { 1, 2 })
            {
                var owner = (await store.SaveAsync(new ContentDraft("post") { Title = "简码文章" + index, Slug = "shortcode-owner-" + index, Status = ContentStatus.Published, Body = BlockTree.Empty }, Ct)).Content!;
                foreach (var (name, bytes) in new[] { ("image.png", ApiClient.Pixel), ("track.mp3", audioBytes), ("second.mp3", audioBytes) })
                {
                    using var stream = new MemoryStream(bytes);
                    var item = (await library.UploadAsync(new MediaUpload { FileName = "shortcode-" + index + "-" + name, Content = stream, AttachedTo = owner.Id, Title = "轨道 </script>" + index, ExtractEmbeddedArtwork = false }, Ct)).Item!;
                    attachments.Add(item);
                }
                var code = new Block
                {
                    Type = "core/code",
                    Attrs = JsonSerializer.SerializeToElement(new { text = literalGallery, formattedText = "<strong>" + literalGallery + "</strong>" }),
                };
                var body = new BlockTree
                {
                    Blocks = [new Block { Type = "core/group", Children = [Shortcode("[gallery]\n[audio]\n[playlist]\n[np_scope] [np_emit] [[np_scope]]"), code] }],
                };
                posts.Add((await store.SaveAsync(owner.ToDraft() with { Body = body }, Ct)).Content!);
            }
            // 图片字幕、视频和安全嵌入也须实际产生非空服务端结果。
            var samples = new[] { "[caption width='120']<img src='/caption.png' alt='图'>说明[/caption]", "[wp_caption width='120']<img src='/caption.png' alt='图'>旧说明[/wp_caption]", "[video src='https://example.org/movie.mp4']", "[embed]https://unknown.example/article[/embed]" };
            foreach (var sample in samples)
            {
                await Check("默认标签：" + sample, async () =>
                {
                    var rendered = (await renderer.RenderBlockAsync(Shortcode(sample), cancellationToken: Ct)).Html.Value;
                    Assert.NotEmpty(rendered);
                    Assert.DoesNotContain(sample, rendered, StringComparison.Ordinal);
                    using var document = Parse(rendered);
                    Assert.NotNull(document.QuerySelector(sample.StartsWith("[embed]", StringComparison.Ordinal) ? "a[href='https://unknown.example/article']" : sample.StartsWith("[video", StringComparison.Ordinal) ? "video[src='https://example.org/movie.mp4']" : "figure.wp-caption"));
                });
            }
            var query = new BlockTree { Blocks = [new Block { Type = "core/group", Children = [new Block { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { search = "简码文章", perPage = 2, order = "asc", orderBy = "title" }), Children = [new Block { Type = "core/post-template", Children = [new Block { Type = "core/group", Children = [new Block { Type = "core/post-content" }] }] }] }] }] };
            var before = posts.Select(post => post.Body.ToJson()).ToArray();
            foreach (var pass in new[] { 1, 2 })
            {
                var result = await renderer.RenderDocumentAsync(query, new BlockRenderOptions { Context = PostData.ContextFor(posts[0]) }, Ct);
                using var document = Parse(result.Html.Value);
                Assert.Equal(2, document.QuerySelectorAll("[data-np-scope]").Length);
                foreach (var post in posts)
                {
                    var marker = Assert.Single(document.QuerySelectorAll("[data-np-scope]"), element => element.GetAttribute("data-np-scope") == post.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    var group = marker.Closest(".np-group")!;
                    var owned = attachments.Where(item => item.AttachedTo == post.Id).ToArray();
                    Assert.Equal(owned.Single(item => item.IsImage).Url, group.QuerySelector("img")!.GetAttribute("src"));
                    Assert.Equal(literalGallery, Assert.Single(group.QuerySelectorAll("pre.np-block-code > code > strong")).TextContent);
                    Assert.Contains(group.QuerySelector(".wp-audio-shortcode")!.GetAttribute("src"), owned.Where(item => !item.IsImage).Select(item => item.Url));
                    var playlist = group.QuerySelector(".wp-playlist")!;
                    Assert.Single(playlist.QuerySelectorAll("audio"));
                    Assert.Single(playlist.QuerySelectorAll("script[type='application/json']"));
                    Assert.DoesNotContain("</script", playlist.QuerySelector("script")!.TextContent, StringComparison.OrdinalIgnoreCase);
                    using var data = JsonDocument.Parse(playlist.QuerySelector("script")!.TextContent);
                    Assert.Equal(2, data.RootElement.GetProperty("tracks").GetArrayLength());
                    Assert.Equal(owned.Where(item => !item.IsImage).Select(item => item.Url).Order(), data.RootElement.GetProperty("tracks").EnumerateArray().Select(track => track.GetProperty("src").GetString()).Order());
                    Assert.Contains("probe:" + post.Id, result.CacheTags);
                    Assert.Contains("[np_scope] [np_scope]", group.InnerHtml, StringComparison.Ordinal);
                }
                Assert.Contains("contents", result.CacheTags);
                Assert.All(attachments, item => Assert.Contains("media:" + item.Id, result.CacheTags));
                Assert.DoesNotContain("np-shortcodes:", result.Html.Value, StringComparison.Ordinal);
                Assert.DoesNotContain('\u0001', result.Html.Value);
                Assert.DoesNotContain('\u0002', result.Html.Value);
                Assert.Equal(before, posts.Select(post => post.Body.ToJson()));
            }
            var page = await site.SendAsync("/shortcode-owner-1", Ct);
            Assert.Equal(200, page.StatusCode);
            Assert.Contains("MediaElementPlayer", page.Body, StringComparison.Ordinal);
            Assert.Contains("data-np-legacy-media", page.Body, StringComparison.Ordinal);
            using var visitor = Parse(page.Body);
            Assert.Equal(literalGallery, Assert.Single(visitor.QuerySelectorAll("pre.np-block-code > code > strong")).TextContent);
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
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
