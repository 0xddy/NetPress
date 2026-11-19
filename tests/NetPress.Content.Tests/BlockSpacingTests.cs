using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Themes;

namespace NetPress.Contents.Tests;

/// <summary>一个真实站点串联四边间距的能力、兼容、安全、存储、修订与主题输出。</summary>
public sealed class BlockSpacingTests
{
    private static readonly string[] Sides = ["top", "bottom", "left", "right"];
    private static readonly (string Name, bool Padding, string[] Margin)[] PluginBlocks =
    [
        ("tests/spacing-enabled", true, Sides),
        ("tests/spacing-disabled", false, []),
        ("tests/spacing-vertical", true, ["top", "bottom"]),
        ("tests/spacing-horizontal", false, ["left", "right"]),
    ];
    private const string CoexistingStyle = "font-size:18px;font-weight:650;line-height:1.6;background-color:#ABC;color:#123456";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 四边间距在完整站点保存修订预览前台遵守能力预设覆盖与安全契约()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SpacingPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var registry = site.Services.GetRequiredService<IBlockRegistry>();
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", users.Admin)).GetProperty("items");
        // 按冻结声明逐项列出全部非空能力，其余核心区块应保持关闭；同时验证 API 投影。
        var coreSpacing = new (string Name, bool Padding, string[] Margin)[]
        {
            ("core/paragraph", true, ["top", "bottom", "left", "right"]),
            ("core/heading", true, ["top", "bottom", "left", "right"]),
            ("core/list", true, ["top", "bottom", "left", "right"]),
            ("core/list-item", true, ["top", "right", "bottom", "left"]),
            ("core/quote", true, ["top", "bottom", "left", "right"]),
            ("core/pullquote", true, ["top", "bottom", "left", "right"]),
            ("core/preformatted", true, ["top", "bottom", "left", "right"]),
            ("core/verse", true, ["top", "bottom", "left", "right"]),
            ("core/math", true, ["top", "bottom", "left", "right"]),
            ("core/code", true, ["top", "bottom"]),
            ("core/footnotes", true, ["top", "bottom", "left", "right"]),
            ("core/image", false, ["top", "bottom", "left", "right"]),
            ("core/icon", true, ["top", "bottom", "left", "right"]),
            ("core/media-text", true, ["top", "bottom", "left", "right"]),
            ("core/cover", true, ["top", "bottom"]),
            ("core/gallery", true, ["top", "right", "bottom", "left"]),
            ("core/video", true, ["top", "right", "bottom", "left"]),
            ("core/embed", false, ["top", "right", "bottom", "left"]),
            ("core/separator", false, ["top", "bottom"]),
            ("core/buttons", true, ["top", "bottom"]),
            ("core/button", true, []),
            ("core/columns", true, ["top", "bottom"]),
            ("core/column", true, []),
            ("core/group", true, ["top", "bottom"]),
            ("core/table", true, ["top", "right", "bottom", "left"]),
            ("core/post-template", true, ["top", "right", "bottom", "left"]),
            ("core/post-content", true, ["top", "right", "bottom", "left"]),
            ("core/post-title", true, ["top", "right", "bottom", "left"]),
            ("core/post-date", true, ["top", "bottom", "left", "right"]),
            ("core/post-excerpt", true, ["top", "right", "bottom", "left"]),
            ("core/read-more", true, ["top", "bottom"]),
            ("core/post-featured-image", true, ["top", "right", "bottom", "left"]),
            ("core/post-author", true, ["top", "right", "bottom", "left"]),
            ("core/post-author-name", true, ["top", "right", "bottom", "left"]),
            ("core/navigation", true, ["top", "bottom", "left", "right"]),
            ("core/navigation-link", true, ["top", "bottom", "left", "right"]),
            ("core/navigation-submenu", true, ["top", "bottom", "left", "right"]),
            ("core/navigation-overlay-close", true, ["top", "bottom", "left", "right"]),
            ("core/site-title", true, ["top", "right", "bottom", "left"]),
            ("core/site-tagline", true, ["top", "right", "bottom", "left"]),
            ("core/spacer", false, ["top", "bottom"]),
            ("core/site-logo", true, ["top", "right", "bottom", "left"]),
            ("core/page-list", true, ["top", "bottom", "left", "right"]),
            ("core/categories", true, ["top", "bottom", "left", "right"]),
            ("core/latest-posts", true, ["top", "bottom", "left", "right"]),
            ("core/term-template", true, ["top", "bottom", "left", "right"]),
            ("core/term-name", true, []),
            ("core/term-count", true, []),
            ("core/term-description", true, ["top", "bottom", "left", "right"]),
            ("core/tag-cloud", true, ["top", "right", "bottom", "left"]),
            ("core/post-author-biography", true, ["top", "bottom", "left", "right"]),
            ("core/post-terms", true, ["top", "bottom", "left", "right"]),
            ("core/post-time-to-read", true, ["top", "bottom", "left", "right"]),
            ("core/post-comments-count", true, ["top", "bottom", "left", "right"]),
            ("core/post-comments-link", true, ["top", "bottom", "left", "right"]),
            ("core/post-comments-form", true, ["top", "bottom", "left", "right"]),
            ("core/query-title", true, ["top", "bottom", "left", "right"]),
            ("core/loginout", true, ["top", "bottom", "left", "right"]),
            ("core/avatar", true, ["top", "bottom", "left", "right"]),
            ("core/search", false, ["top", "bottom", "left", "right"]),
            ("core/archives", true, ["top", "bottom", "left", "right"]),
            ("core/breadcrumbs", true, ["top", "bottom", "left", "right"]),
            ("core/comments", true, ["top", "bottom", "left", "right"]),
            ("core/comment-template", true, ["top", "bottom", "left", "right"]),
            ("core/comments-title", true, ["top", "bottom", "left", "right"]),
            ("core/comment-author-name", true, ["top", "bottom", "left", "right"]),
            ("core/comment-date", true, ["top", "bottom", "left", "right"]),
            ("core/comment-content", true, []),
            ("core/query-total", true, ["top", "bottom", "left", "right"]),
            ("core/comment-edit-link", true, ["top", "bottom", "left", "right"]),
            ("core/comment-reply-link", true, ["top", "bottom", "left", "right"]),
            ("core/comments-pagination-numbers", true, ["top", "bottom", "left", "right"]),
            ("core/latest-comments", true, ["top", "bottom", "left", "right"]),
            ("core/rss", true, ["top", "bottom", "left", "right"]),
            ("core/social-links", true, ["top", "bottom", "left", "right"]),
            ("core/audio", true, ["top", "bottom", "left", "right"]),
            ("core/playlist", true, ["top", "bottom", "left", "right"]),
            ("core/details", true, ["top", "bottom", "left", "right"]),
            ("core/accordion", true, ["top", "bottom"]),
            ("core/accordion-item", true, ["top", "bottom"]),
            ("core/accordion-heading", true, []),
            ("core/accordion-panel", true, []),
            ("core/tabs", true, ["top", "bottom", "left", "right"]),
            ("core/tab-list", true, []),
            ("core/tab-panels", true, []),
            ("core/tab-panel", true, []),
            ("core/file", true, ["top", "bottom", "left", "right"]),
        }.ToDictionary(static item => item.Name, StringComparer.Ordinal);
        var expectedSpacing = registry.All.Where(static item => item.Name.StartsWith("core/", StringComparison.Ordinal))
            .Select(item => coreSpacing.TryGetValue(item.Name, out var expected) ? expected : (Name: item.Name, Padding: false, Margin: Array.Empty<string>()));
        Assert.All(coreSpacing.Keys, name => Assert.NotNull(registry.Find(name)));
        foreach (var (name, padding, margin) in PluginBlocks.Concat(expectedSpacing))
        {
            var definition = registry.Find(name);
            Assert.NotNull(definition);
            Assert.Equal(padding, definition.Supports.Padding);
            Assert.Equal(margin, definition.Supports.Margin);
            var exported = Assert.Single(definitions.EnumerateArray(), item => item.GetProperty("name").GetString() == name).GetProperty("supports");
            Assert.Equal(padding, exported.GetProperty("padding").GetBoolean());
            Assert.Equal(margin, exported.GetProperty("margin").EnumerateArray().Select(static item => item.GetString()));
            Assert.False(exported.TryGetProperty("paddingTop", out _));
            Assert.False(exported.TryGetProperty("customMarginLeft", out _));
        }

        // 故意让单边槽位早于整体槽位，捕获逐预设交错生成 CSS 导致的覆盖回归。
        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().SaveAsync("aurora", new ThemeSettings
            {
                Styles = JsonSerializer.SerializeToElement(JsonNode.Parse("""
                    {"settings":{"spacing":{"spacingSizes":[
                      {"slug":"early","name":"先登记","size":".5rem"},
                      {"slug":"late","name":"后登记","value":"3rem","size":"99px"}]}}}
                    """)),
            }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        var palette = (await RequestAsync(site, "GET", "/api/v1/blocks/palette", users.Subscriber)).GetProperty("spacing");
        foreach (var (slug, name, value) in new[] { ("early", "先登记", ".5rem"), ("late", "后登记", "3rem") })
        {
            var preset = Assert.Single(palette.EnumerateArray(), item => item.GetProperty("slug").GetString() == slug);
            Assert.Equal(name, preset.GetProperty("name").GetString());
            Assert.Equal(value, preset.GetProperty("value").GetString());
            Assert.Equal(value, Assert.Single(site.Services.GetRequiredService<IThemePalette>().Spacing, item => item.Slug == slug).Value);
        }

        var body = BlockTree.Parse("""
            {"v":1,"ignoredHookedBlocks":["tests/footer"],"blocks":[
              {"id":"lead","name":"四边导语","type":"core/heading","v":1,
               "visibility":{"future":{"keep":[1,true,"扩展"]}},
               "bindings":{"subtitle":{"source":"tests/extra","args":{"key":"保留"}}},
               "ignoredHookedBlocks":["tests/after-lead"],
               "attrs":{"text":"<strong>间距正文</strong>","className":"spacing-lead extra-spacing","anchor":"spacing-anchor","style":"spacing-card",
                 "customFontSize":"18px","fontWeight":"650","lineHeight":"1.6","customBackgroundColor":"#ABC","customTextColor":"#123456",
                 "padding":"late","paddingTop":"early","customPaddingTop":"99px","customPaddingBottom":"0","customPaddingLeft":"2%","customPaddingRight":".25em",
                 "marginTop":"early","customMarginTop":"-99px","customMarginBottom":"-1rem","customMarginLeft":"-2vw","customMarginRight":"-3vh",
                 "lock":{"move":true},"metadata":{"plugin":{"keep":["原值",null,3]}},"futureSpacing":{"keep":["auto",null]}}},
              {"id":"heading","type":"core/heading","attrs":{"text":"旧版预设","className":"spacing-heading","padding":"late","marginTop":"early","marginBottom":"late"}},
              {"id":"list","type":"core/list","attrs":{"className":"spacing-list","ordered":true,"start":3,
                "paddingTop":"early","paddingBottom":"late","paddingLeft":"early","paddingRight":"late",
                "marginTop":"late","marginBottom":"early","marginLeft":"late","marginRight":"early"},"children":[
                {"id":"item","type":"core/list-item","attrs":{"text":"四边列表项","className":"spacing-item",
                  "customPaddingTop":"1px","customPaddingBottom":"2%","customPaddingLeft":".3em","customPaddingRight":"4rem",
                  "customMarginTop":"-1px","customMarginBottom":"-2%","customMarginLeft":"-.3em","customMarginRight":"-4rem"}}]},
              {"id":"group","type":"core/group","attrs":{"className":"spacing-group","padding":"late",
                "customPaddingTop":"1px","customPaddingBottom":"2px","customPaddingLeft":"3px","customPaddingRight":"4px",
                "marginTop":"early","customMarginBottom":"-2px","marginLeft":"early","marginRight":"late","customMarginLeft":"-8px","customMarginRight":"-9px"}},
              {"id":"plain","type":"core/paragraph","attrs":{"text":"旧正文","className":"spacing-plain"}}
            ]}
            """);
        var appearances = new List<(string Selector, string? Style, string[] Classes)>
        {
            (".spacing-lead", CoexistingStyle + ";padding-bottom:0;padding-left:2%;padding-right:.25em;margin-bottom:-1rem;margin-left:-2vw;margin-right:-3vh",
                ["has-background", "has-text-color", "has-padding-late", "has-padding-top-early", "has-margin-top-early"]),
            (".spacing-heading", null, ["has-padding-late", "has-margin-top-early", "has-margin-bottom-late"]),
            (".spacing-list", null, ["has-padding-top-early", "has-padding-bottom-late", "has-padding-left-early", "has-padding-right-late",
                "has-margin-top-late", "has-margin-bottom-early", "has-margin-left-late", "has-margin-right-early"]),
            (".spacing-item", "padding-top:1px;padding-bottom:2%;padding-left:.3em;padding-right:4rem;margin-top:-1px;margin-bottom:-2%;margin-left:-.3em;margin-right:-4rem", []),
            (".spacing-group", "padding-top:1px;padding-bottom:2px;padding-left:3px;padding-right:4px;margin-bottom:-2px", ["has-padding-late", "has-margin-top-early"]),
            (".spacing-plain", null, []),
        };

        void Add(string key, Dictionary<string, object?> attrs, string? style, params string[] classes)
        {
            attrs["className"] = "spacing-" + key;
            attrs["text"] = "间距边界样例";
            body.Blocks = [.. body.Blocks, new Block { Id = key, Type = "core/paragraph", Attrs = JsonSerializer.SerializeToElement(attrs) }];
            appearances.Add((".spacing-" + key, style, classes));
        }

        // 每一种单位都经过全部八个方向；负值仅外边距输出，内边距仍原样存储。
        foreach (var (value, index) in new[] { "0", "12px", "2%", ".5em", "1.25rem", "2vw", "3vh" }.Select((value, index) => (value, index)))
        {
            var margin = value == "0" ? "0" : "-" + value;
            Add("unit-" + index, SpacingAttrs(null, value, null, margin), Declarations(value, margin));
            if (value != "0")
            {
                Add("negative-" + index, SpacingAttrs(null, margin, null, margin), Declarations(null, margin));
            }
        }

        Add("unknown", SpacingAttrs("removed-2025", "9px", "removed-2025", "-9px", "removed-overall"), null,
            ["has-padding-removed-overall", .. Classes("padding", "removed-2025", Sides), .. Classes("margin", "removed-2025", Sides)]);
        Add("fallback", SpacingAttrs("early\n", "1px", "bad\" onmouseover=\"dirty()", "-2px", "late\n"), Declarations("1px", "-2px"));
        Add("nonstring", SpacingAttrs(12, "1px", new { slug = "early" }, "-2px"), Declarations("1px", "-2px"));
        Add("priority", SpacingAttrs("early", "9px", "late", "-9px", "late"), null,
            ["has-padding-late", .. Classes("padding", "early", Sides), .. Classes("margin", "late", Sides)]);

        object?[] invalid =
        [
            null, "", "auto", "inherit", "initial", "unset", "1", "-1", "-0", "+1px", "1PX", "1pt", "1ch", "1svh", "1e2px", "1.px",
            "calc(1px + 1vw)", "var(--space)", "url(javascript:dirty())", "1px;position:fixed",
            "1px\" onmouseover=\"dirty()", "1px\n", "1px\r\n", "\n1px", " 1px", "1px ",
            12, true, new[] { "1px" }, new { value = "1px" },
        ];
        for (var index = 0; index < invalid.Length; index++)
        {
            Add("invalid-" + index, SpacingAttrs(null, invalid[index], null, invalid[index]), null);
        }

        foreach (var (name, padding, margin) in PluginBlocks)
        {
            var attrs = SpacingAttrs(null, "2px", null, "-3px", "late");
            var key = name.Replace('/', '-');
            attrs["className"] = key;
            attrs["text"] = "清单能力卡片";
            body.Blocks = [.. body.Blocks, new Block { Id = name, Type = name, Attrs = JsonSerializer.SerializeToElement(attrs) }];
            var declarations = new List<string>();
            if (padding)
            {
                declarations.AddRange(Sides.Select(side => $"padding-{side}:2px"));
            }

            declarations.AddRange(margin.Select(side => $"margin-{side}:-3px"));
            appearances.Add(("." + key, declarations.Count == 0 ? null : string.Join(';', declarations), padding ? ["has-padding-late"] : []));
        }

        var created = await RequestAsync(site, "POST", "/api/v1/content/post", users.Admin,
            new { title = "四边间距完整站点", slug = "block-spacing", status = "published", body }, StatusCodes.Status201Created);
        AssertBody(body, created);
        var id = created.GetProperty("id").GetInt64();
        var path = $"/api/v1/content/post/{id}";
        await AssertStoredAsync(site, users.Admin, path, id, body);
        var revisions = (await RequestAsync(site, "GET", path + "/revisions", users.Admin)).GetProperty("items");
        var revisionId = Assert.Single(revisions.EnumerateArray()).GetProperty("id").GetInt64();
        AssertBody(body, await RequestAsync(site, "GET", $"{path}/revisions/{revisionId}", users.Admin));
        await AssertRenderingAsync(site, users.Admin, body, appearances);

        var originalLead = appearances[0];
        var edited = BlockTree.Parse(body.ToJson());
        var lead = JsonNode.Parse(edited.Blocks[0].Attrs!.Value.GetRawText())!.AsObject();
        lead["padding"] = "early";
        foreach (var side in Sides)
        {
            lead["padding" + Suffix(side)] = "late";
            lead["customPadding" + Suffix(side)] = "8px";
        }

        // 更改旧整体与已设置的四边后，四边预设仍优先，自定义值不抢占同边预设。
        edited.Blocks[0].Attrs = JsonSerializer.SerializeToElement(lead);
        AssertBody(edited, await RequestAsync(site, "PUT", path, users.Admin, new { body = edited }));
        await AssertStoredAsync(site, users.Admin, path, id, edited);
        appearances[0] = (".spacing-lead", CoexistingStyle + ";margin-bottom:-1rem;margin-left:-2vw;margin-right:-3vh",
            ["has-background", "has-text-color", "has-padding-early", .. Classes("padding", "late", Sides), "has-margin-top-early"]);
        await AssertRenderingAsync(site, users.Admin, edited, appearances);

        // 清除四边恢复旧整体；再清除整体，颜色、排版、锚点和区块样式仍共存。
        foreach (var side in Sides)
        {
            lead["padding" + Suffix(side)] = null;
            lead["customPadding" + Suffix(side)] = null;
        }

        foreach (var overall in new string?[] { "early", null })
        {
            lead["padding"] = overall;
            edited.Blocks[0].Attrs = JsonSerializer.SerializeToElement(lead);
            AssertBody(edited, await RequestAsync(site, "PUT", path, users.Admin, new { body = edited }));
            await AssertStoredAsync(site, users.Admin, path, id, edited);
            appearances[0] = (".spacing-lead", CoexistingStyle + ";margin-bottom:-1rem;margin-left:-2vw;margin-right:-3vh",
                overall is null ? ["has-background", "has-text-color", "has-margin-top-early"] : ["has-background", "has-text-color", "has-padding-early", "has-margin-top-early"]);
            await AssertRenderingAsync(site, users.Admin, edited, appearances);
        }

        AssertBody(body, await RequestAsync(site, "POST", $"{path}/revisions/{revisionId}/restore", users.Admin));
        await AssertStoredAsync(site, users.Admin, path, id, body);
        AssertBody(body, await RequestAsync(site, "GET", $"{path}/revisions/{revisionId}", users.Admin));
        appearances[0] = originalLead;
        await AssertRenderingAsync(site, users.Admin, body, appearances);
    }

    private static string Suffix(string side) => char.ToUpperInvariant(side[0]) + side[1..];

    private static Dictionary<string, object?> SpacingAttrs(object? paddingPreset, object? padding, object? marginPreset, object? margin, object? overall = null)
    {
        var attrs = new Dictionary<string, object?> { ["padding"] = overall };
        foreach (var side in Sides)
        {
            attrs["padding" + Suffix(side)] = paddingPreset;
            attrs["customPadding" + Suffix(side)] = padding;
            attrs["margin" + Suffix(side)] = marginPreset;
            attrs["customMargin" + Suffix(side)] = margin;
        }

        return attrs;
    }

    private static string[] Classes(string kind, string preset, IEnumerable<string> sides) =>
        sides.Select(side => $"has-{kind}-{side}-{preset}").ToArray();

    private static string Declarations(string? padding, string margin) => string.Join(';',
        (padding is null ? Enumerable.Empty<string>() : Sides.Select(side => $"padding-{side}:{padding}"))
        .Concat(Sides.Select(side => $"margin-{side}:{margin}")));

    private static async Task AssertStoredAsync(TestSite site, ClaimsPrincipal user, string path, long id, BlockTree expected)
    {
        AssertBody(expected, await RequestAsync(site, "GET", path, user));
        await using var scope = site.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, Ct);
        Assert.NotNull(stored);
        Assert.Equal(expected.ToJson(), stored.Body.ToJson());
    }

    private static async Task AssertRenderingAsync(TestSite site, ClaimsPrincipal user, BlockTree tree,
        IReadOnlyList<(string Selector, string? Style, string[] Classes)> appearances)
    {
        var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", user, new { tree });
        var page = await site.SendAsync("/block-spacing", Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        foreach (var html in new[] { preview.GetProperty("html").GetString()!, page.Body })
        {
            using var document = new HtmlParser().ParseDocument(html);
            foreach (var (selector, style, classes) in appearances)
            {
                var element = Assert.Single(document.QuerySelectorAll(selector));
                Assert.Equal(style, element.GetAttribute("style"));
                Assert.Equal(classes.Order(StringComparer.Ordinal), element.ClassList.Where(static name => name.StartsWith("has-", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            }

            var lead = Assert.Single(document.QuerySelectorAll("h2.spacing-lead"));
            Assert.Equal("spacing-anchor", lead.Id);
            Assert.Contains("is-style-spacing-card", lead.ClassList);
            Assert.Contains("extra-spacing", lead.ClassList);
            Assert.Equal("<strong>间距正文</strong>", lead.InnerHtml);
            Assert.Equal("3", Assert.Single(document.QuerySelectorAll("ol.spacing-list")).GetAttribute("start"));
            Assert.Single(document.QuerySelectorAll("ol.spacing-list > li.spacing-item"));
            Assert.Empty(document.QuerySelectorAll("[onmouseover]"));
        }

        using var front = new HtmlParser().ParseDocument(page.Body);
        var stylesheet = Assert.Single(front.QuerySelectorAll("link#np-styles")).GetAttribute("href")!;
        var css = await site.SendAsync(stylesheet, Ct);
        Assert.Equal(StatusCodes.Status200OK, css.StatusCode);
        var presets = site.Services.GetRequiredService<IThemePalette>().Spacing;
        var lastOverall = -1;
        foreach (var preset in presets)
        {
            var rule = $".has-padding-{preset.Slug}{{padding:{preset.Value}}}";
            Assert.Contains(rule, css.Body, StringComparison.Ordinal);
            lastOverall = Math.Max(lastOverall, css.Body.IndexOf(rule, StringComparison.Ordinal));
        }

        foreach (var preset in presets)
        {
            foreach (var kind in new[] { "padding", "margin" })
            {
                foreach (var side in Sides)
                {
                    var rule = $".has-{kind}-{side}-{preset.Slug}{{{kind}-{side}:{preset.Value}}}";
                    Assert.Contains(rule, css.Body, StringComparison.Ordinal);
                    Assert.True(css.Body.IndexOf(rule, StringComparison.Ordinal) > lastOverall, $"单边规则必须晚于全部整体预设：{rule}");
                }
            }
        }

        Assert.DoesNotContain(".has-padding-removed-overall{", css.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(".has-margin-left-removed-2025{", css.Body, StringComparison.Ordinal);
    }

    private static void AssertBody(BlockTree expected, JsonElement response) =>
        Assert.Equal(expected.ToJson(), BlockTree.Parse(response.GetProperty("body").GetRawText()).ToJson());

    private static async Task<JsonElement> RequestAsync(TestSite site, string method, string path, ClaimsPrincipal user,
        object? body = null, int status = StatusCodes.Status200OK)
    {
        var response = await ApiClient.SendAsync(site, method, path, body, user, cancellationToken: Ct);
        Assert.True(response.StatusCode == status, $"{method} {path} 应为 {status}，实际 {response.StatusCode}：{response.Body}");
        return ApiClient.Json(response);
    }

    /// <summary>通过真实清单读取器登记完整、禁用和部分方向能力，复用段落渲染器。</summary>
    public sealed class SpacingPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.Registry<IBlockStyleRegistry>().AddStyle("core/heading", "spacing-card", "间距卡片");
            foreach (var (name, padding, margin) in PluginBlocks)
            {
                var manifest = JsonSerializer.Serialize(new
                {
                    name,
                    title = "间距能力卡片",
                    attributes = new { text = new { type = "richtext" } },
                    content = new { kind = "inline", attribute = "text" },
                    supports = new { spacing = new { padding, margin } },
                });
                shell.Blocks.Add(BlockManifestReader.Read(manifest, null) with { Render = BlockRender.With<ParagraphBlock>() });
            }
        }
    }
}
