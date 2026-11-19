using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming;
using NetPress.Theming.Liquid;
using NetPress.Theming.Views;

namespace NetPress.Contents.Tests;

/// <summary>
/// 把临时目录里的 <c>blocks/{名字}/block.json</c> 登记进站点。正常站点由 <c>BlockRegistryContributor</c> 扫插件包目录，
/// 测试夹具里插件目录等于程序集目录，所以这里直接用 <see cref="BlockManifestReader"/> 读同一份清单再登记：
/// 定义（含 <c>render</c> 解析出的绝对模板路径）与扫描出来的完全一样。
/// </summary>
public sealed class ManifestBlockPlugin : Plugin
{
    /// <summary>临时插件目录（含 <c>blocks/</c>）；建站之前设，建完清掉。</summary>
    public static string? Root { get; set; }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        if (Root is not { Length: > 0 } root)
        {
            return;
        }

        foreach (var manifest in Directory.GetFiles(Path.Combine(root, BlockManifestReader.BlocksFolder), BlockManifestReader.FileName, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            shell.Blocks.Add(BlockManifestReader.ReadFile(manifest));
        }
    }
}

/// <summary>
/// 区块渲染的主题侧：插件 <c>block.json</c> 的 Liquid 区块模板与坏模板 / 缺模板的兜底（一个带清单插件的站点）；
/// 主题 <c>blocks/</c> 覆盖插件与核心的区块模板（临时主题目录）；<c>content.body</c> 的异步渲染、全局样式表的预设类与基础布局、调色板（一个裸站点）。
/// </summary>
public sealed class BlockThemingTests
{
    private const string CardManifest = """
        {
          "name": "acme/card",
          "title": "卡片",
          "category": "widgets",
          "attributes": {
            "heading": { "type": "string", "default": "无题" },
            "note": { "type": "richtext" },
            "tone": { "type": "string", "default": "plain" }
          },
          "content": { "kind": "blocks" },
          "supports": {
            "align": [ "wide", "full" ],
            "color": { "background": true, "text": true },
            "spacing": { "padding": true, "margin": [ "top" ] },
            "anchor": true
          },
          "usesContext": [ "contentId", "contentType" ],
          "render": "render.liquid"
        }
        """;

    private const string PluginTemplate =
        "<section{{ block.wrapper_attributes }} data-from=\"plugin\" data-type=\"{{ block.type }}\" data-tone=\"{{ attrs.tone }}\">"
        + "<h3>{{ attrs.heading }}</h3>{{ children }}"
        + "<p class=\"encoded\">{{ attrs.note }}</p><p class=\"formatted\">{{ attrs.note | raw }}</p>"
        + "<footer>{{ context.contentType }}#{{ context.contentId }}/{{ block.attrs.heading }}</footer></section>";

    private const string CardBlock = """
        {
          "id": "card-block",
          "type": "acme/card",
          "attrs": { "heading": "卡片标题", "note": "<strong>注</strong><script>badRawMarker()</script>", "align": "wide", "backgroundColor": "primary", "textColor": "muted", "anchor": "card-1" },
          "children": [ { "type": "core/paragraph", "attrs": { "text": "子段落" } } ]
        }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 插件区块按blockjson的Liquid模板渲染坏模板与缺模板只记日志()
    {
        var root = TempPath("plugin");
        WriteBlock(root, "card", CardManifest, PluginTemplate);
        WriteBlock(root, "broken", """{ "name": "acme/broken", "title": "坏模板", "render": "render.liquid" }""", "{% if %}");
        var gone = Path.Combine(root, "blocks", "gone");
        Directory.CreateDirectory(gone);
        await File.WriteAllTextAsync(Path.Combine(gone, "block.json"), """{ "name": "acme/gone", "title": "没模板", "render": "render.liquid" }""", Ct);
        try
        {
            ManifestBlockPlugin.Root = root;
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ManifestBlockPlugin)], cancellationToken: Ct);
            var id = await SeedAsync(site, $$"""
                {
                  "blocks": [
                    {{CardBlock}},
                    { "type": "acme/broken" },
                    { "type": "acme/gone" },
                    { "type": "core/paragraph", "attrs": { "text": "照样输出" } }
                  ]
                }
                """);

            var response = await site.SendAsync("/hello-world", Ct);
            Assert.Equal(200, response.StatusCode);
            var html = response.Body;

            // —— 步骤：模板来自插件包 ——
            // attrs（含补上的缺省值）、children、context 与 supports 包装都到位
            Assert.Contains("data-from=\"plugin\"", html, StringComparison.Ordinal);
            Assert.Contains("data-type=\"acme/card\"", html, StringComparison.Ordinal);
            Assert.Contains("data-tone=\"plain\"", html, StringComparison.Ordinal);
            Assert.Contains("<h3>卡片标题</h3>", html, StringComparison.Ordinal);
            Assert.Contains("<p class=\"encoded\">&lt;strong&gt;注&lt;/strong&gt;</p>", html, StringComparison.Ordinal);
            Assert.Contains("<p class=\"formatted\"><strong>注</strong></p>", html, StringComparison.Ordinal);
            Assert.DoesNotContain("badRawMarker()", html, StringComparison.Ordinal);
            Assert.Contains("<p>子段落</p>", html, StringComparison.Ordinal);
            Assert.Contains("class=\"alignwide has-background has-primary-background-color has-text-color has-muted-color\"", html, StringComparison.Ordinal);
            Assert.Contains("id=\"card-1\"", html, StringComparison.Ordinal);
            Assert.Contains($"<footer>post#{id}/卡片标题</footer>", html, StringComparison.Ordinal);

            // —— 步骤：模板缺失或出错只记日志，不让整页失败 ——
            Assert.Contains("<p>照样输出</p>", html, StringComparison.Ordinal);
        }
        finally
        {
            ManifestBlockPlugin.Root = null;
            Delete(root);
        }
    }

    [Fact]
    public async Task 主题的blocks目录覆盖插件与核心的区块模板()
    {
        var root = TempPath("plugin");
        var themes = TempPath("themes");
        WriteBlock(root, "card", CardManifest, PluginTemplate);
        CopyDirectory(Path.Combine(SiteFactory.ThemesPath, "aurora"), Path.Combine(themes, "aurora"));
        Directory.CreateDirectory(Path.Combine(themes, "aurora", "blocks", "acme"));
        Directory.CreateDirectory(Path.Combine(themes, "aurora", "blocks", "core"));
        await File.WriteAllTextAsync(
            Path.Combine(themes, "aurora", "blocks", "acme", "card.liquid"),
            "<aside{{ block.wrapper_attributes }} data-from=\"theme\">{{ '卡片' | t }}:{{ attrs.heading }}{{ children }}</aside>",
            Ct);
        await File.WriteAllTextAsync(
            Path.Combine(themes, "aurora", "blocks", "core", "quote.liquid"),
            "<blockquote{{ block.wrapper_attributes }} data-from=\"theme\">{{ attrs.text }}</blockquote>",
            Ct);
        try
        {
            ManifestBlockPlugin.Root = root;
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ManifestBlockPlugin)], null, "aurora", themes, Ct);
            _ = await SeedAsync(site, $$"""{ "blocks": [ {{CardBlock}} ] }""");

            // 同名的主题模板赢过 block.json 里的 render.liquid
            var html = (await site.SendAsync("/hello-world", Ct)).Body;
            Assert.Contains("data-from=\"theme\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain("data-from=\"plugin\"", html, StringComparison.Ordinal);
            Assert.Contains("卡片:卡片标题", html, StringComparison.Ordinal);
            Assert.Contains("<p>子段落</p>", html, StringComparison.Ordinal);

            // 核心区块（定义里是 C# 渲染器）：主题的 blocks/core/quote.liquid 被认出来，渲染出的是模板的输出
            var templates = Assert.IsType<LiquidBlockTemplateRenderer>(site.Shell.Services.GetRequiredService<IBlockTemplateRenderer>());
            Assert.True(templates.HasThemeTemplate("core/quote"));
            Assert.True(templates.HasThemeTemplate("acme/card"));
            Assert.False(templates.HasThemeTemplate("core/paragraph"));

            var quote = site.Shell.Services.GetRequiredService<IBlockRegistry>().Find("core/quote")!;
            var block = BlockTree.Parse("""{ "blocks": [ { "type": "core/quote", "attrs": { "text": "引用的话", "align": "full" } } ] }""").Blocks[0];
            var rendered = await templates.RenderAsync(
                new BlockTemplateRequest(quote, new BlockRenderContext(block, quote, [], new Dictionary<string, object?>(StringComparer.Ordinal), site.Shell.Services, Ct, new BlockWrapperAttributes(["alignfull"], null))),
                Ct);
            Assert.Equal("<blockquote class=\"alignfull\" data-from=\"theme\">引用的话</blockquote>", rendered.Value);

            // 端到端：管线先问主题有没有覆盖模板，有就用它，核心的 C# 渲染器让位
            var viaPipeline = (await site.Shell.Services.GetRequiredService<IBlockRenderer>().RenderAsync(new BlockTree { Blocks = [block] }, cancellationToken: Ct)).Value;
            Assert.Contains("data-from=\"theme\"", viaPipeline, StringComparison.Ordinal);
            Assert.DoesNotContain("<blockquote><p>", viaPipeline, StringComparison.Ordinal);
        }
        finally
        {
            ManifestBlockPlugin.Root = null;
            Delete(root);
            Delete(themes);
        }
    }

    [Fact]
    public async Task 正文异步渲染全局样式表与调色板()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        _ = await SeedAsync(site, """
            { "blocks": [
              { "type": "core/quote", "attrs": { "text": "异步渲染的正文", "citation": "出处" } },
              { "type": "core/paragraph", "attrs": { "text": "设备排版", "customFontSize": "20px", "viewportStyles": {
                "@mobile": { "typography": { "fontSize": "34px" } },
                "@tablet": { "typography": { "lineHeight": 1.8, "fontSize": "35px;display:none" } }
              } } },
              { "type": "core/group", "attrs": { "layout": { "type": "flex", "flexWrap": "nowrap" }, "viewportStyles": {
                "@mobile": {
                  "layout": { "orientation": "vertical", "justifyContent": "center" },
                  "color": { "background": "var:preset|color|primary" },
                  "background": { "backgroundImage": { "url": "/sample;wide.png" }, "backgroundPosition": "center center" },
                  "elements": { "link": { "color": { "text": "#345678" } } },
                  "spacing": { "padding": "var:preset|spacing|30", "blockGap": "10px" },
                  "border": { "width": "3px", "radius": { "topLeft": "7px" } },
                  "dimensions": { "minHeight": "180px" }
                }
              } }, "children": [
                { "type": "core/paragraph", "attrs": { "text": "设备布局子项", "viewportStyles": {
                  "@mobile": { "layout": { "selfStretch": "fill" }, ":hover": { "color": { "text": "#a1b2c3" } } }
                } } }
              ] },
              { "type": "core/buttons", "children": [
                { "type": "core/button", "attrs": { "text": "设备按钮", "url": "/target", "viewportStyles": {
                  ":focus-visible": { "color": { "background": "#456789" } },
                  "@mobile": {
                    "dimensions": { "width": "var:preset|dimension|100" },
                    ":hover": { "color": { "background": "#234567" } }
                  }
                } } }
              ] }
            ] }
            """);

        // —— 步骤：正文异步渲染且仍然懒 ——
        // 单页：content.body 经异步成员访问器渲染
        var single = (await site.SendAsync("/hello-world", Ct)).Body;
        Assert.Contains("<blockquote class=\"np-block-quote\"><p>异步渲染的正文</p><cite>出处</cite></blockquote>", single, StringComparison.Ordinal);
        Assert.Contains("@media (width <= 480px)", single, StringComparison.Ordinal);
        Assert.Contains("font-size:34px!important", single, StringComparison.Ordinal);
        Assert.Contains("line-height:1.8!important", single, StringComparison.Ordinal);
        Assert.Contains("style=\"font-size:20px\"", single, StringComparison.Ordinal);
        Assert.DoesNotContain("font-size:35px;display:none", single, StringComparison.Ordinal);
        Assert.Contains("background-color:var(--np-color-primary)!important", single, StringComparison.Ordinal);
        Assert.Contains("background-image:url(\"/sample\\3b wide.png\")!important", single, StringComparison.Ordinal);
        Assert.Contains("background-position:center center!important", single, StringComparison.Ordinal);
        Assert.Contains("color:#345678!important", single, StringComparison.Ordinal);
        Assert.Contains("padding-left:var(--np-spacing-30)!important", single, StringComparison.Ordinal);
        Assert.Contains("gap:10px!important", single, StringComparison.Ordinal);
        Assert.Contains("border-style:solid!important", single, StringComparison.Ordinal);
        Assert.Contains("border-width:3px!important", single, StringComparison.Ordinal);
        Assert.Contains("border-top-left-radius:7px!important", single, StringComparison.Ordinal);
        Assert.Contains("min-height:180px!important", single, StringComparison.Ordinal);
        Assert.Contains("flex-direction:column!important", single, StringComparison.Ordinal);
        Assert.Contains("align-items:center!important", single, StringComparison.Ordinal);
        Assert.Contains("flex-grow:1!important", single, StringComparison.Ordinal);
        Assert.Contains(".np-button-box:has(", single, StringComparison.Ordinal);
        Assert.Contains("--np-button-width:100%!important", single, StringComparison.Ordinal);
        Assert.Contains(":hover{background-color:#234567!important", single, StringComparison.Ordinal);
        Assert.Contains(":focus-visible{background-color:#456789!important", single, StringComparison.Ordinal);
        Assert.DoesNotContain("#a1b2c3", single, StringComparison.Ordinal);

        // 列表页模板只用标题与摘要：一块都不渲染（懒）
        var home = (await site.SendAsync("/", Ct)).Body;
        Assert.DoesNotContain("异步渲染的正文", home, StringComparison.Ordinal);

        // 视图对象自己也能验证：没访问 body 之前 body_rendered 为假
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var views = scope.ServiceProvider.GetRequiredService<ContentViewFactory>();
            var list = await views.CreateAsync((await contents.QueryAsync(new ContentQuery { Types = ["post"] }, Ct)).Items, Ct);
            Assert.False(list[0].BodyRendered);
        }

        // —— 步骤：全局样式表里有预设类与对齐类 ——
        var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();
        var css = runtime.StylesCss!;

        Assert.Contains(".np-block-code{font-family:", css, StringComparison.Ordinal);                                                   // 三级规则还在
        Assert.Contains(".has-primary-color{color:var(--np-color-primary)}", css, StringComparison.Ordinal);
        Assert.Contains(".has-primary-background-color{background-color:var(--np-color-primary)}", css, StringComparison.Ordinal);
        Assert.Contains(".has-padding-30{padding:1rem}", css, StringComparison.Ordinal);
        Assert.Contains(".has-margin-top-60{margin-top:3rem}", css, StringComparison.Ordinal);
        Assert.Contains(".has-margin-bottom-10{margin-bottom:0.5rem}", css, StringComparison.Ordinal);
        Assert.Contains(".alignwide{max-width:1200px;margin-left:auto;margin-right:auto}", css, StringComparison.Ordinal);
        Assert.Contains(".alignfull{max-width:none;width:100%}", css, StringComparison.Ordinal);
        Assert.Contains(".alignleft{float:left", css, StringComparison.Ordinal);
        Assert.Contains(".alignright{float:right", css, StringComparison.Ordinal);
        Assert.Contains(".aligncenter{", css, StringComparison.Ordinal);
        Assert.Contains(".has-text-align-center{text-align:center}", css, StringComparison.Ordinal);
        Assert.Contains(".has-text-align-right{text-align:right}", css, StringComparison.Ordinal);
        Assert.Contains(".has-text-align-left{text-align:left}", css, StringComparison.Ordinal);

        // 预设类在三级规则之后：同样是类选择器时，编辑器里选的颜色压得住主题的区块默认样式
        Assert.True(css.IndexOf(".has-primary-color{", StringComparison.Ordinal) > css.IndexOf(".np-block-code{font-family:", StringComparison.Ordinal));

        // 没有主题也有一整套（核心默认兜底），wideSize 跟着主题走
        Assert.Contains(".alignwide{max-width:1200px", StyleCss.Presets(runtime.Settings)!, StringComparison.Ordinal);
        Assert.Contains(".alignwide{max-width:960px", StyleCss.Presets(Json("""{ "layout": { "wideSize": "960px" } }"""))!, StringComparison.Ordinal);
        Assert.Contains(".alignwide{max-width:1200px", StyleCss.Presets(null)!, StringComparison.Ordinal);

        // 真的出到样式表端点上
        var served = await site.SendAsync($"/_themes/_styles/{runtime.StylesHash}.css", Ct);
        Assert.Contains(".alignwide{", served.Body, StringComparison.Ordinal);

        // —— 步骤：全局样式表最前面是核心区块的基础布局 ——
        // 七个区块各自的布局兜底（主题没写也排得像样）
        Assert.Contains(".np-columns{display:flex", css, StringComparison.Ordinal);
        Assert.Contains(".np-column{flex:1 1 0;", css, StringComparison.Ordinal);
        Assert.Contains(".np-column[style*=\"flex-basis\"]{flex-grow:0}", css, StringComparison.Ordinal);
        Assert.Contains(".np-columns.is-vertically-aligned-center{align-items:center}", css, StringComparison.Ordinal);
        Assert.Contains(".np-columns.is-vertically-aligned-bottom{align-items:flex-end}", css, StringComparison.Ordinal);
        Assert.Contains("@media (max-width:781px){", css, StringComparison.Ordinal);
        Assert.Contains(".np-gallery{display:grid", css, StringComparison.Ordinal);
        Assert.Contains(".np-gallery[data-columns=\"4\"]{grid-template-columns:repeat(4,minmax(0,1fr))}", css, StringComparison.Ordinal);
        Assert.Contains(".np-gallery__item img{display:block", css, StringComparison.Ordinal);
        Assert.Contains(".np-buttons{display:flex", css, StringComparison.Ordinal);
        Assert.Contains(".np-button{display:inline-block", css, StringComparison.Ordinal);
        Assert.Contains("background:var(--np-color-primary,#111)", css, StringComparison.Ordinal);
        Assert.Contains(".np-button:where(.is-style-outline){", css, StringComparison.Ordinal);
        Assert.Contains(".np-table,.npe-table{width:100%;border-collapse:collapse}", css, StringComparison.Ordinal);
        Assert.Contains(".np-table th,.np-table td,.npe-table th,.npe-table td{padding:", css, StringComparison.Ordinal);
        Assert.Contains(".np-embed:not(.np-embed--wordpress,.np-embed--fixed,.np-embed--rich) iframe{width:100%;height:auto;aspect-ratio:var(--np-embed-ratio,16/9)}", css, StringComparison.Ordinal);
        Assert.Contains(".np-embed--fixed iframe{max-width:100%}", css, StringComparison.Ordinal);
        Assert.Contains(".np-video video{display:block", css, StringComparison.Ordinal);
        Assert.Contains(".np-image img{display:block;max-width:100%", css, StringComparison.Ordinal);

        // 顺序：基础布局 → theme.json 三级规则 → 预设与对齐类。基础布局最弱，主题压得住
        var basics = css.IndexOf(".np-columns{display:flex", StringComparison.Ordinal);
        Assert.True(basics >= 0 && basics < css.IndexOf(".np-block-code{font-family:", StringComparison.Ordinal));
        Assert.True(basics < css.IndexOf(".has-primary-color{", StringComparison.Ordinal));

        // 画布样式表：同一串规则改写到 .npe-canvas 之下，编辑器里所见即所得
        var canvas = await EditorStylesPipeline.BuildAsync(runtime, Ct);
        Assert.Contains(".npe-canvas .np-columns{display:flex", canvas, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas .np-column[style*=\"flex-basis\"]{flex-grow:0}", canvas, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas .np-gallery__item img{", canvas, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas .npe-table{width:100%;border-collapse:collapse}", canvas, StringComparison.Ordinal);
        Assert.Contains("@container npe-canvas-width (min-width:782px){\n.npe-canvas .np-columns{flex-wrap:nowrap}", canvas, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-block-code{font-family:", canvas, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas .has-primary-color{", canvas, StringComparison.Ordinal);

        // —— 步骤：调色板读合并后的设置 ——
        var palette = site.Shell.Services.GetRequiredService<IThemePalette>();
        Assert.Empty(palette.Gradients);
        Assert.Contains("--wp--preset--gradient--pale-ocean:", canvas, StringComparison.Ordinal);
        runtime.ApplySettings(new ThemeSettings { Styles = Json("""{"settings":{"color":{"defaultGradients":true,"gradients":[{"slug":"midnight","gradient":"radial-gradient(#123 0%,#fed 100%)"}]}}}""") });
        Assert.Equal(12, palette.Gradients.Count);
        Assert.Equal("radial-gradient(#123 0%,#fed 100%)", palette.Gradients.Single(static p => p.Slug == "midnight").Value);

        // Aurora 的三个槽在前（同 slug 覆盖核心默认），核心默认补的 muted / border 在后
        Assert.Equal(["primary", "surface", "text", "muted", "border"], palette.Colors.Select(static c => c.Slug));
        Assert.Equal("#2f5fd0", palette.Colors[0].Value);
        Assert.Equal("主色", palette.Colors[0].Name);
        Assert.Equal(["sm", "md", "lg", "xl"], palette.FontSizes.Select(static f => f.Slug));
        Assert.Equal("1.75rem", palette.FontSizes.Single(static f => f.Slug == "xl").Value);

        // 间距刻度来自核心默认（Aurora 没声明 spacingSizes）
        Assert.Equal(["10", "20", "30", "40", "50", "60"], palette.Spacing.Select(static s => s.Slug));
        Assert.Equal("1rem", palette.Spacing.Single(static s => s.Slug == "30").Value);
        Assert.Equal("最小", palette.Spacing[0].Name);

        // 风格变体改了颜色，调色板跟着变
        runtime.ApplySettings(new ThemeSettings { Variation = "dark" });
        Assert.Equal("#8ab4f8", palette.Colors[0].Value);

        runtime.ApplySettings(new ThemeSettings
        {
            Styles = Json("""{"settings":{"typography":{"defaultFontSizes":false,"fontSizes":[{"slug":"reading","name":"正文","size":"19px"}]}}}""")
        });
        Assert.Equal(["md", "xl", "reading"], palette.FontSizes.Select(static item => item.Slug));
        Assert.Contains("--np-font-size-sm:0.875rem", runtime.TokensCss, StringComparison.Ordinal);
    }

    private static System.Text.Json.JsonElement Json(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string TempPath(string kind) => Path.Combine(Path.GetTempPath(), "netpress-tests", $"blocktheme-{kind}-{Guid.NewGuid():N}");

    private static void WriteBlock(string root, string name, string manifest, string template)
    {
        var directory = Path.Combine(root, "blocks", name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "block.json"), manifest);
        File.WriteAllText(Path.Combine(directory, "render.liquid"), template);
    }

    private static void Delete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // 留给系统临时目录清理
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }

    /// <summary>写一条正文是给定区块树的已发布文章，返回它的 ID。</summary>
    private static async Task<long> SeedAsync(TestSite site, string tree)
    {
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("区块站", "https://example.test/", "zh-CN", "Asia/Shanghai", cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var saved = await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "Hello World",
            Slug = "hello-world",
            Status = ContentStatus.Published,
            Excerpt = "摘要",
            Body = BlockTree.Parse(tree),
        }, Ct);
        return saved.Content!.Id;
    }
}
