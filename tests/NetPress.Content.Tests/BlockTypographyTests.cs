using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Themes;

namespace NetPress.Contents.Tests;

/// <summary>一个站点串联排版清单、REST 能力与预设、正文保存重读、预览及主题前台输出。</summary>
public sealed class BlockTypographyTests
{
    private const string EnabledType = "tests/typography-enabled";
    private const string DisabledType = "tests/typography-default";
    private const string PartialType = "tests/typography-partial";

    private static readonly string[] Manifests =
    [
        """
        {
          "name":"tests/typography-enabled","title":"排版卡片",
          "attributes":{"text":{"type":"richtext"}},"content":{"kind":"inline","attribute":"text"},
          "supports":{"typography":{"fontSize":true,"fontFamily":true,"fontWeight":true,"fontStyle":true,
            "lineHeight":true,"letterSpacing":true,"textDecoration":true,"textTransform":true}}
        }
        """,
        """
        {
          "name":"tests/typography-default","title":"旧版卡片",
          "attributes":{"text":{"type":"richtext"}},"content":{"kind":"inline","attribute":"text"}
        }
        """,
        """
        {
          "name":"tests/typography-partial","title":"局部排版卡片",
          "attributes":{"text":{"type":"richtext"}},"content":{"kind":"inline","attribute":"text"},
          "supports":{"typography":{"fontSize":true,"fontFamily":false,"fontWeight":true,"fontStyle":false,
            "lineHeight":true,"letterSpacing":false,"textDecoration":true,"textTransform":false}}
        }
        """,
    ];

    private static readonly (string Name, Func<BlockSupports, bool> Read)[] Capabilities =
    [
        ("fontSize", static supports => supports.FontSize),
        ("fontFamily", static supports => supports.FontFamily),
        ("fontWeight", static supports => supports.FontWeight),
        ("fontStyle", static supports => supports.FontStyle),
        ("lineHeight", static supports => supports.LineHeight),
        ("letterSpacing", static supports => supports.LetterSpacing),
        ("textDecoration", static supports => supports.TextDecoration),
        ("textTransform", static supports => supports.TextTransform),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 排版从清单与主题预设到文章保存重读和前台预览遵守能力与安全边界()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(TypographyPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var registry = site.Services.GetRequiredService<IBlockRegistry>();

        // 清单走既有读取器和站点注册管线，REST 将八项能力展开为驼峰布尔字段。
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", users.Admin)).GetProperty("items");
        foreach (var manifest in Manifests)
        {
            var source = JsonNode.Parse(manifest)!;
            var name = source["name"]!.GetValue<string>();
            var definition = registry.Find(name);
            Assert.NotNull(definition);
            var exported = Assert.Single(definitions.EnumerateArray(), item => item.GetProperty("name").GetString() == name).GetProperty("supports");
            Assert.False(exported.TryGetProperty("typography", out _));
            foreach (var (property, read) in Capabilities)
            {
                var enabled = source["supports"]?["typography"]?[property]?.GetValue<bool>() ?? false;
                Assert.Equal(enabled, read(definition.Supports));
                Assert.Equal(enabled, exported.GetProperty(property).GetBoolean());
                Assert.False(read(new BlockSupports()));
                Assert.False(read(BlockSupports.None));
            }
        }

        foreach (var name in new[] { "core/paragraph", "core/heading", "core/list", "core/list-item" })
        {
            var definition = registry.Find(name)!;
            var supports = Assert.Single(definitions.EnumerateArray(), item => item.GetProperty("name").GetString() == name).GetProperty("supports");
            Assert.True(definition.Supports.BackgroundColor);
            Assert.True(definition.Supports.TextColor);
            Assert.True(supports.GetProperty("backgroundColor").GetBoolean());
            Assert.True(supports.GetProperty("textColor").GetBoolean());
            foreach (var (property, read) in Capabilities)
            {
                Assert.True(read(definition.Supports));
                Assert.True(supports.GetProperty(property).GetBoolean());
            }
        }

        // 通过主题设置存储叠加预设，WordPress 别名与 value 同时存在时以 value 为准。
        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().SaveAsync("aurora", new ThemeSettings
            {
                Styles = JsonSerializer.SerializeToElement(JsonNode.Parse("""
                    {"settings":{
                      "typography":{
                        "fontFamilies":[
                          {"slug":"editorial","name":"正文衬线","fontFamily":"Georgia, serif"},
                          {"slug":"preferred","name":"优先字体","value":"Arial, sans-serif","fontFamily":"ignored-family"}],
                        "fontSizes":[
                          {"slug":"editorial","name":"正文字号","size":"1.375rem"},
                          {"slug":"preferred","name":"优先字号","value":"2rem","size":"99px"}]},
                      "color":{"palette":[
                        {"slug":"ink","name":"墨色","color":"#234567"},
                        {"slug":"paper","name":"纸色","value":"#fefefe","color":"#ff0000"}]}
                    }}
                    """)),
            }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        var palette = await RequestAsync(site, "GET", "/api/v1/blocks/palette", users.Subscriber);
        AssertPreset(palette, "fontFamilies", "editorial", "正文衬线", "Georgia, serif");
        AssertPreset(palette, "fontFamilies", "preferred", "优先字体", "Arial, sans-serif");
        AssertPreset(palette, "fontSizes", "editorial", "正文字号", "1.375rem");
        AssertPreset(palette, "fontSizes", "preferred", "优先字号", "2rem");
        AssertPreset(palette, "colors", "ink", "墨色", "#234567");
        AssertPreset(palette, "colors", "paper", "纸色", "#fefefe");
        var themePalette = site.Services.GetRequiredService<IThemePalette>();
        Assert.Equal("Georgia, serif", Assert.Single(themePalette.FontFamilies, static preset => preset.Slug == "editorial").Value);

        var body = BlockTree.Parse("""
            {"v":1,"ignoredHookedBlocks":["tests/article-footer"],"blocks":[
              {"id":"lead","name":"导语排版","v":1,"type":"core/paragraph",
               "visibility":{"viewport":{"mobile":false},"future":{"keep":[1,true,"扩展"]}},
               "bindings":{"subtitle":{"source":"tests/extra","args":{"key":"保留"}}},
               "ignoredHookedBlocks":["tests/after-lead"],
               "attrs":{"className":"typography-lead","text":"<strong>排版正文</strong><script>dirty()</script>",
                 "dropCap":true,"textColor":"ink","backgroundColor":"paper",
                 "fontSize":"editorial","customFontSize":"2.25rem","fontFamily":"editorial","fontWeight":"650",
                 "fontStyle":"italic","lineHeight":"1.6","letterSpacing":"-.02em","textDecoration":"underline","textTransform":"uppercase",
                 "lock":{"move":true},"metadata":{"plugin":{"keep":["原值",null,3]}}}},
              {"id":"heading","type":"core/heading","attrs":{"className":"typography-heading","text":"预设标题",
                 "fontSize":"editorial","fontFamily":"preferred","fontWeight":"1000","fontStyle":"normal",
                 "lineHeight":"0","letterSpacing":"normal","textDecoration":"line-through","textTransform":"capitalize"}},
              {"id":"list","name":"排版列表","type":"core/list","attrs":{"className":"typography-list","ordered":true,"start":3,
                 "customFontSize":"1.1em","fontFamily":"editorial","fontWeight":"bold","fontStyle":"italic",
                 "lineHeight":"1.5","letterSpacing":"2%","textDecoration":"none","textTransform":"lowercase"},"children":[
                {"id":"item","name":"列表项元数据","type":"core/list-item","attrs":{"className":"typography-item","text":"列表正文",
                  "customFontSize":"18px","fontFamily":"preferred","fontWeight":"1","fontStyle":"normal",
                  "lineHeight":".9","letterSpacing":"0","textDecoration":"underline","textTransform":"none"}}]},
              {"id":"malicious","type":"core/paragraph","attrs":{"className":"typography-malicious","text":"恶意值仍可编辑",
                 "fontSize":"editorial\n","customFontSize":"12px;position:fixed","fontFamily":"serif\" onmouseover=\"dirty()",
                 "fontWeight":"1001","fontStyle":"oblique","lineHeight":"1.5em","letterSpacing":".1em;color:red",
                 "textDecoration":"blink","textTransform":"uppercase\n"}},
              {"id":"fallback","type":"core/paragraph","attrs":{"className":"typography-fallback","text":"坏自定义值回退预设",
                 "fontSize":"editorial","customFontSize":"calc(1rem + 1vw)","lineHeight":"-1"}},
              {"id":"legacy","type":"core/paragraph","attrs":{"className":"typography-legacy","text":"旧正文没有排版属性"}}
            ]}
            """);

        // 相同已保存属性同时交给全开、缺省关闭和部分启用的清单区块。
        var cardAttrs = """
            {"text":"清单卡片","fontSize":"editorial","customFontSize":"3vw","fontFamily":"editorial",
             "fontWeight":"normal","fontStyle":"italic","lineHeight":"1.25","letterSpacing":"-1px",
             "textDecoration":"none","textTransform":"lowercase"}
            """;
        var cards = new[] { EnabledType, DisabledType, PartialType }.Select(type =>
        {
            var attrs = JsonNode.Parse(cardAttrs)!.AsObject();
            attrs["className"] = type.Replace('/', '-');
            return new Block { Type = type, Id = type, Attrs = JsonSerializer.SerializeToElement(attrs) };
        });
        body.Blocks = [.. body.Blocks, .. cards];

        // 同篇文章里的响应式字号和字距，包含全部长度单位及不允许逃逸的输入。
        var lengths = new (string Size, string Spacing, string? Expected)[]
        {
            ("14px", "-1px", "font-size:14px;letter-spacing:-1px"),
            (".9em", ".2em", "font-size:.9em;letter-spacing:.2em"),
            ("1.2rem", "-.05rem", "font-size:1.2rem;letter-spacing:-.05rem"),
            ("2vw", "-.1vw", "font-size:2vw;letter-spacing:-.1vw"),
            ("3vh", ".1vh", "font-size:3vh;letter-spacing:.1vh"),
            ("-1px", "1", null),
            ("50%", "calc(1px + 1vw)", null),
            ("12px\n", "1px\n", null),
            ("1rem\" onmouseover=\"dirty()", "url(javascript:dirty())", null),
        };
        body.Blocks = [.. body.Blocks, .. lengths.Select((value, index) => new Block
        {
            Type = "core/paragraph",
            Attrs = JsonSerializer.SerializeToElement(new { text = "长度样例", className = $"typography-length-{index}", customFontSize = value.Size, letterSpacing = value.Spacing }),
        })];

        var expected = BlockTree.Parse(body.ToJson());
        var leadAttrs = JsonNode.Parse(expected.Blocks[0].Attrs!.Value.GetRawText())!.AsObject();
        leadAttrs["text"] = "<strong>排版正文</strong>";
        expected.Blocks[0].Attrs = JsonSerializer.SerializeToElement(leadAttrs);
        var created = await RequestAsync(site, "POST", "/api/v1/content/post", users.Admin,
            new { title = "排版场景", slug = "block-typography", status = "published", body }, StatusCodes.Status201Created);
        AssertBody(expected, created);
        var path = $"/api/v1/content/post/{created.GetProperty("id").GetInt64()}";
        AssertBody(expected, await RequestAsync(site, "GET", path, users.Admin));
        await using (var scope = site.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(created.GetProperty("id").GetInt64(), Ct);
            Assert.NotNull(stored);
            Assert.Equal(expected.ToJson(), stored.Body.ToJson());
        }

        var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { tree = expected });
        var page = await site.SendAsync("/block-typography", Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        using var front = new HtmlParser().ParseDocument(page.Body);
        using var editor = new HtmlParser().ParseDocument(preview.GetProperty("html").GetString()!);
        foreach (var document in new[] { front, editor })
        {
            AssertStyle(document, ".typography-lead", "font-size:2.25rem;font-family:var(--np-font-family-editorial);font-weight:650;font-style:italic;line-height:1.6;letter-spacing:-.02em;text-decoration:underline;text-transform:uppercase");
            AssertStyle(document, ".typography-heading", "font-size:var(--np-font-size-editorial);font-family:var(--np-font-family-preferred);font-weight:1000;font-style:normal;line-height:0;letter-spacing:normal;text-decoration:line-through;text-transform:capitalize");
            AssertStyle(document, ".typography-list", "font-size:1.1em;font-family:var(--np-font-family-editorial);font-weight:bold;font-style:italic;line-height:1.5;letter-spacing:2%;text-decoration:none;text-transform:lowercase");
            Assert.Equal("3", document.QuerySelector("ol.typography-list")!.GetAttribute("start"));
            AssertStyle(document, ".typography-item", "font-size:18px;font-family:var(--np-font-family-preferred);font-weight:1;font-style:normal;line-height:.9;letter-spacing:0;text-decoration:underline;text-transform:none");
            AssertStyle(document, ".tests-typography-enabled", "font-size:3vw;font-family:var(--np-font-family-editorial);font-weight:normal;font-style:italic;line-height:1.25;letter-spacing:-1px;text-decoration:none;text-transform:lowercase");
            AssertStyle(document, ".tests-typography-default", null);
            AssertStyle(document, ".tests-typography-partial", "font-size:3vw;font-weight:normal;line-height:1.25;text-decoration:none");
            AssertStyle(document, ".typography-malicious", null);
            AssertStyle(document, ".typography-fallback", "font-size:var(--np-font-size-editorial)");
            AssertStyle(document, ".typography-legacy", null);
            for (var index = 0; index < lengths.Length; index++)
            {
                AssertStyle(document, $".typography-length-{index}", lengths[index].Expected);
            }

            var lead = Assert.Single(document.QuerySelectorAll("p.typography-lead"));
            Assert.True(lead.ClassList.Contains("has-drop-cap"));
            Assert.True(lead.ClassList.Contains("has-ink-color"));
            Assert.True(lead.ClassList.Contains("has-paper-background-color"));
            Assert.Equal("<strong>排版正文</strong>", lead.InnerHtml);
            Assert.Empty(document.QuerySelectorAll("[onmouseover]"));
        }

        // 前台实际输出令牌并引用共享样式表，预设值和段落样式都从主题管线到达页面。
        var tokens = Assert.Single(front.QuerySelectorAll("head style"), static element => element.TextContent.Contains("--np-font-size-editorial:", StringComparison.Ordinal)).TextContent;
        foreach (var declaration in new[]
        {
            "--np-font-family-editorial:Georgia, serif;", "--np-font-family-preferred:Arial, sans-serif;",
            "--np-font-size-editorial:1.375rem;", "--np-font-size-preferred:2rem;", "--np-color-ink:#234567;", "--np-color-paper:#fefefe;",
        })
        {
            Assert.Contains(declaration, tokens, StringComparison.Ordinal);
        }

        var stylesheet = Assert.Single(front.QuerySelectorAll("link#np-styles")).GetAttribute("href")!;
        var css = await site.SendAsync(stylesheet, Ct);
        Assert.Equal(StatusCodes.Status200OK, css.StatusCode);
        Assert.Contains(".has-ink-color{color:var(--np-color-ink)}", css.Body, StringComparison.Ordinal);
        Assert.Contains(".has-drop-cap:not(:focus)::first-letter{float:left;font-size:8.4em;line-height:.68;font-weight:100", css.Body, StringComparison.Ordinal);
        Assert.Contains(":where(p.has-background){padding:1.25em 2.375em}", css.Body, StringComparison.Ordinal);
        Assert.Contains(":where(p.has-text-color) a{color:inherit}", css.Body, StringComparison.Ordinal);

        // 编辑器将两个字号写成 null 后保存，再打开和预览均清除字号，其他排版和元数据完整保留。
        var reopened = BlockTree.Parse((await RequestAsync(site, "GET", path, users.Admin)).GetProperty("body").GetRawText());
        var clearedAttrs = JsonNode.Parse(reopened.Blocks[0].Attrs!.Value.GetRawText())!.AsObject();
        clearedAttrs["fontSize"] = null;
        clearedAttrs["customFontSize"] = null;
        reopened.Blocks[0].Attrs = JsonSerializer.SerializeToElement(clearedAttrs);
        AssertBody(reopened, await RequestAsync(site, "PUT", path, users.Admin, new { body = reopened }));
        var cleared = await RequestAsync(site, "GET", path, users.Admin);
        AssertBody(reopened, cleared);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("body").GetProperty("blocks")[0].GetProperty("attrs").GetProperty("fontSize").ValueKind);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("body").GetProperty("blocks")[0].GetProperty("attrs").GetProperty("customFontSize").ValueKind);
        var clearedPage = await site.SendAsync("/block-typography", Ct);
        Assert.Equal(StatusCodes.Status200OK, clearedPage.StatusCode);
        var clearedPreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { block = reopened.Blocks[0] });
        foreach (var html in new[] { clearedPage.Body, clearedPreview.GetProperty("html").GetString()! })
        {
            using var document = new HtmlParser().ParseDocument(html);
            AssertStyle(document, ".typography-lead", "font-family:var(--np-font-family-editorial);font-weight:650;font-style:italic;line-height:1.6;letter-spacing:-.02em;text-decoration:underline;text-transform:uppercase");
        }

        // SDK 保留旧构造方式，插件显式设置的样式也必须经过属性编码。
        Assert.True(new BlockWrapperAttributes([], null).IsEmpty);
        var wrapper = new BlockWrapperAttributes([], null) { Style = "font-family:\"A&B\"" };
        Assert.False(wrapper.IsEmpty);
        Assert.Equal(" style=\"font-family:&quot;A&amp;B&quot;\"", wrapper.ToAttributes());
    }

    private static void AssertStyle(IDocument document, string selector, string? expected) =>
        Assert.Equal(expected, Assert.Single(document.QuerySelectorAll(selector)).GetAttribute("style"));

    private static void AssertPreset(JsonElement palette, string group, string slug, string name, string value)
    {
        var preset = Assert.Single(palette.GetProperty(group).EnumerateArray(), item => item.GetProperty("slug").GetString() == slug);
        Assert.Equal(name, preset.GetProperty("name").GetString());
        Assert.Equal(value, preset.GetProperty("value").GetString());
    }

    private static void AssertBody(BlockTree expected, JsonElement response) =>
        Assert.Equal(expected.ToJson(), BlockTree.Parse(response.GetProperty("body").GetRawText()).ToJson());

    private static async Task<JsonElement> RequestAsync(TestSite site, string method, string path, ClaimsPrincipal user, object? body = null, int status = StatusCodes.Status200OK)
    {
        var response = await ApiClient.SendAsync(site, method, path, body, user, cancellationToken: Ct);
        Assert.True(response.StatusCode == status, $"{method} {path} 应为 {status}，实际 {response.StatusCode}：{response.Body}");
        return ApiClient.Json(response);
    }

    /// <summary>用真实清单读取器登记三种能力组合，复用核心段落渲染器消费管线包装属性。</summary>
    public sealed class TypographyPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            foreach (var manifest in Manifests)
            {
                shell.Blocks.Add(BlockManifestReader.Read(manifest, null) with { Render = BlockRender.With<ParagraphBlock>() });
            }
        }
    }
}
