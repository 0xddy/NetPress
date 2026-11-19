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

/// <summary>一个站点串联容器布局的清单、存储、修订、主题、预览和缓存重放。</summary>
public sealed class BlockLayoutTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string DefaultGap = "var(--np-style-block-gap,1.2rem)";
    private static readonly (string Key, string Supports, bool Layout, bool Gap)[] Capabilities =
    [
        ("enabled", """{"layout":true,"spacing":{"blockGap":true}}""", true, true),
        ("object", """{"layout":{},"spacing":{"blockGap":true}}""", true, true),
        ("layout-only", """{"layout":{"future":true},"spacing":{"blockGap":false}}""", true, false),
        ("null-gap", """{"layout":true,"spacing":{"blockGap":null}}""", true, false),
        ("missing-gap", """{"layout":true}""", true, false),
        ("disabled", """{"layout":false,"spacing":{"blockGap":true}}""", false, true),
        ("absent", """{"spacing":{"blockGap":true}}""", false, true),
        ("empty", "{}", false, false),
    ];

    [Fact]
    public async Task 容器布局在一个站点往返修订并隔离嵌套间距且缓存命中重放全部样式()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(LayoutPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var registry = site.Services.GetRequiredService<IBlockRegistry>();
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", users.Admin)).GetProperty("items");
        var termTemplateDefinition = definitions.EnumerateArray().Single(static item => item.GetProperty("name").GetString() == "core/term-template");
        Assert.Equal("core/terms-query", termTemplateDefinition.GetProperty("ancestor")[0].GetString());
        Assert.False(new BlockSupports().Layout);
        Assert.False(new BlockSupports().BlockGap);
        // 按钮组缺省、清空和不带类型的作者布局都按原生 flex 呈现，不回写作者属性。
        foreach (var buttonAttrs in new[]
        {
            new JsonObject(),
            new JsonObject { ["layout"] = null },
            new JsonObject { ["layout"] = new JsonObject() },
            new JsonObject { ["layout"] = new JsonObject { ["orientation"] = "vertical" } },
        })
        {
            var block = new Block { Type = "core/buttons", Attrs = JsonSerializer.SerializeToElement(buttonAttrs) };
            var before = block.Attrs.Value.GetRawText();
            var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { block });
            Assert.Contains("is-layout-flex", preview.GetProperty("html").GetString(), StringComparison.Ordinal);
            Assert.Contains(Styles(preview), static css => css.Contains("display:flex", StringComparison.Ordinal));
            Assert.Equal(before, block.Attrs.Value.GetRawText());
        }
        foreach (var definition in registry.All.Where(static item => item.Name.StartsWith("core/", StringComparison.Ordinal)))
        {
            AssertCapabilities(definition.Name,
                definition.Name is "core/cover" or "core/buttons" or "core/column" or "core/group" or "core/query" or "core/query-pagination" or "core/post-template" or "core/post-content" or "core/navigation" or "core/latest-posts" or "core/terms-query" or "core/term-template" or "core/social-links" or "core/details" or "core/accordion" or "core/accordion-item" or "core/accordion-panel" or "core/tabs" or "core/tab-list" or "core/tab-panel",
                definition.Name is "core/quote" or "core/cover" or "core/gallery" or "core/columns" or "core/column" or "core/group" or "core/post-template" or "core/post-content" or "core/latest-posts" or "core/term-template" or "core/social-links" or "core/details" or "core/accordion" or "core/accordion-item" or "core/accordion-panel" or "core/tabs" or "core/tab-list" or "core/tab-panel" or "core/navigation");
        }

        foreach (var (key, _, layout, gap) in Capabilities)
            AssertCapabilities("tests/layout-" + key, layout, gap);

        // 清单默认值只参与呈现；显式属性声明优先，作者清空布局后恢复各自默认。
        foreach (var (name, defaultMode) in new[] { ("fallback", "flex"), ("explicit", "constrained"), ("grid", "grid") })
        {
            var type = "tests/layout-default-" + name;
            Assert.Equal(defaultMode, registry.Find(type)!.Attribute("layout")!.Default!.Value.GetProperty("type").GetString());
            foreach (var reset in new[] { false, true })
            {
                var defaultAttrs = new JsonObject();
                if (reset)
                    defaultAttrs["layout"] = null;
                var block = new Block { Type = type, Attrs = JsonSerializer.SerializeToElement(defaultAttrs) };
                if (name == "grid")
                {
                    block.Children = [new Block { Type = "core/group", Attrs = JsonSerializer.SerializeToElement(new { gridSpan = new { columnSpan = 2 } }) }];
                }
                var before = block.Attrs.Value.GetRawText();
                var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { block });
                Assert.Contains("is-layout-" + defaultMode, preview.GetProperty("html").GetString(), StringComparison.Ordinal);
                Assert.NotEmpty(Styles(preview));
                if (name == "grid")
                {
                    Assert.Contains(Styles(preview), static css => css.Contains("grid-column:span 2", StringComparison.Ordinal) && css.Contains("180px", StringComparison.Ordinal));
                }
                Assert.Equal(before, block.Attrs.Value.GetRawText());
            }
        }

        foreach (var (layout, declarations) in new (object, string)[]
        {
            (new { type = "flex", flexWrap = "nowrap", justifyContent = "space-between" }, "flex-direction:row;flex-wrap:nowrap;align-items:center;justify-content:space-between"),
            (new { type = "flex", orientation = "vertical", justifyContent = "stretch", verticalAlignment = "bottom" }, "flex-direction:column;flex-wrap:wrap;align-items:stretch;justify-content:flex-end"),
        })
        {
            var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin,
                new { block = new { type = "core/group", attrs = new { layout, customBlockGap = "9px" } } });
            Assert.Contains("is-layout-flex", preview.GetProperty("html").GetString(), StringComparison.Ordinal);
            Assert.Contains(Styles(preview), rule => rule.Contains(declarations + ";gap:9px", StringComparison.Ordinal));
        }

        var grid = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new
        {
            block = new
            {
                type = "core/group",
                attrs = new { layout = new { type = "grid", columnCount = 4, minimumColumnWidth = "180px", autoFit = true }, customBlockGap = "9px" },
                children = new[] { new { type = "core/paragraph", attrs = new { text = "第二列起跨两列与两行", gridSpan = new { columnSpan = 2, rowSpan = 2 }, gridPosition = new { columnStart = 2, rowStart = 1 } } } },
            },
        });
        Assert.Contains("is-layout-grid", grid.GetProperty("html").GetString(), StringComparison.Ordinal);
        Assert.Contains("np-grid-span-2-2-at-2-1", grid.GetProperty("html").GetString(), StringComparison.Ordinal);
        Assert.Contains(Styles(grid), rule => rule.Contains("repeat(auto-fit,minmax(max(min(180px,100%),(100% - (9px * 3)) / 4),1fr))", StringComparison.Ordinal));
        Assert.Contains(Styles(grid), rule => rule.Contains("grid-column:2 / span 2;grid-row:1 / span 2", StringComparison.Ordinal) &&
            rule.Contains("@container (max-width:calc(3 * 180px + 2 * 24px))", StringComparison.Ordinal));

        void AssertCapabilities(string name, bool layout, bool gap)
        {
            var definition = registry.Find(name);
            Assert.NotNull(definition);
            Assert.True(layout == definition.Supports.Layout, $"{name}.supports.layout：预期 {layout}，实际 {definition.Supports.Layout}");
            Assert.True(gap == definition.Supports.BlockGap, $"{name}.supports.blockGap：预期 {gap}，实际 {definition.Supports.BlockGap}");
            var projected = Assert.Single(definitions.EnumerateArray(), item => item.GetProperty("name").GetString() == name).GetProperty("supports");
            Assert.Equal(layout, projected.GetProperty("layout").GetBoolean());
            Assert.Equal(gap, projected.GetProperty("blockGap").GetBoolean());
            Assert.False(projected.TryGetProperty("spacing", out _));
        }

        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().SaveAsync("aurora", new ThemeSettings
            {
                Styles = JsonSerializer.SerializeToElement(JsonNode.Parse("""
                    {"settings":{"spacing":{"spacingSizes":[{"slug":"roomy","name":"宽松","size":"3rem"}]}},
                     "styles":{"spacing":{"blockGap":"roomy"}}}
                    """)),
            }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        var tree = BlockTree.Parse("""
            {"v":1,"ignoredHookedBlocks":["tests/footer"],"blocks":[
              {"id":"outer","name":"布局外层","type":"core/group",
               "visibility":{"future":{"keep":[1,true]}},"ignoredHookedBlocks":["tests/after"],
               "bindings":{"subtitle":{"source":"tests/future","args":{"keep":"原值"}}},
               "attrs":{"className":"layout-outer","anchor":"layout-anchor","padding":"roomy",
                 "customPaddingLeft":"2rem","customPaddingRight":"4px","blockGap":"roomy","customBlockGap":"99px",
                 "layout":{"type":"constrained","contentSize":"640px","wideSize":"90vw","justifyContent":"left","future":{"keep":[null,"扩展"]}},
                 "metadata":{"plugin":{"keep":[true,3]}},"futureLayout":["保留",null]},
               "children":[
                 {"type":"core/paragraph","attrs":{"text":"普通正文","className":"layout-normal"}},
                 {"type":"core/group","attrs":{"className":"layout-wide","align":"wide"}},
                 {"type":"core/group","attrs":{"className":"layout-full","align":"full"}},
                 {"type":"core/group","attrs":{"className":"layout-inner","layout":{"type":"default"},"customBlockGap":".5em"},"children":[
                   {"type":"core/paragraph","attrs":{"text":"内部甲"}},{"type":"core/paragraph","attrs":{"text":"内部乙"}}]}]},
              {"type":"core/group","attrs":{"className":"layout-legacy","layout":{"type":"constrained","justifyContent":"right"},"padding":"roomy"}},
              {"type":"core/group","attrs":{"className":"layout-global","layout":{"type":"constrained"}}},
              {"type":"core/group","attrs":{"className":"layout-default"}},
              {"type":"core/paragraph","attrs":{"text":"不支持布局","className":"layout-unsupported","layout":{"type":"constrained"},"customBlockGap":"42px"}}
            ]}
            """);
        var expected = new List<Appearance>
        {
            new("layout-outer", "constrained", "var(--np-spacing-roomy)", "640px", "90vw", "0", "auto", "2rem", "4px"),
            new("layout-inner", "flow", ".5em"),
            new("layout-wide", "flow", DefaultGap),
            new("layout-full", "flow", DefaultGap),
            new("layout-legacy", "constrained", DefaultGap, "var(--np-layout-content,none)", "var(--np-layout-wide,none)", "auto", "0", "var(--np-spacing-roomy,0px)", "var(--np-spacing-roomy,0px)"),
            new("layout-global", "constrained", DefaultGap, "var(--np-layout-content,none)", "var(--np-layout-wide,none)"),
            new("layout-default", "flow", DefaultGap),
            new("layout-unsupported", null),
        };

        void Add(string key, string type, object? layout, object? gap, object? custom, Appearance appearance)
        {
            tree.Blocks = [.. tree.Blocks, new Block
            {
                Id = key, Type = type,
                Attrs = JsonSerializer.SerializeToElement(new { className = key, layout, blockGap = gap, customBlockGap = custom }),
            }];
            expected.Add(appearance);
        }

        foreach (var (key, _, layout, gap) in Capabilities)
        {
            var name = "layout-cap-" + key;
            Add(name, "tests/layout-" + key, new { type = "constrained", wideSize = "75%", justifyContent = "right" }, null, "7px",
                new(name, layout ? "constrained" : null, gap ? "7px" : DefaultGap, "75%", "75%", "auto", "0"));
        }

        // 宽度和间距接受六种非负单位与零；只设一边时另一边采用同一个宽度。
        foreach (var (value, index) in new[] { "0", "12px", ".5em", "1.25rem", "20vw", "30vh", "75%" }.Select((value, index) => (value, index)))
        {
            var name = "layout-unit-" + index;
            Add(name, "core/group", new { type = "constrained", contentSize = value, justifyContent = "center" }, null, value,
                new(name, "constrained", value, value, value));
        }

        object?[] invalid = ["", "-1px", "+1px", "1", "1PX", "1pt", "calc(1px + 1vw)", "var(--bad)", "1px;position:fixed", "1px\n", "1px\" onmouseover=\"dirty()", 12, true, new[] { "2px" }, new { value = "2px" }];
        for (var i = 0; i < invalid.Length; i++)
        {
            var name = "layout-invalid-" + i;
            Add(name, "core/group", new { type = "constrained", contentSize = invalid[i], wideSize = invalid[i], justifyContent = "left;position:fixed" }, "bad\" onmouseover=\"dirty()", invalid[i],
                new(name, "constrained", DefaultGap, "var(--np-layout-content,none)", "var(--np-layout-wide,none)"));
        }

        object[] unknownLayouts = [new { type = "future-grid", contentSize = "600px" }, "constrained", true, 7, new[] { "default" }, new { type = 12 }];
        for (var i = 0; i < unknownLayouts.Length; i++)
        {
            var name = "layout-unknown-" + i;
            Add(name, "core/group", unknownLayouts[i], "roomy", "42px", new(name, null));
        }

        var created = await RequestAsync(site, "POST", "/api/v1/content/post", users.Admin,
            new { title = "容器布局完整站点", slug = "block-layout", status = "published", body = tree }, StatusCodes.Status201Created);
        var id = created.GetProperty("id").GetInt64();
        var path = $"/api/v1/content/post/{id}";
        AssertBody(tree, created);
        await AssertStoredAsync(tree);
        var revisions = (await RequestAsync(site, "GET", path + "/revisions", users.Admin)).GetProperty("items");
        var revisionId = Assert.Single(revisions.EnumerateArray()).GetProperty("id").GetInt64();
        AssertBody(tree, await RequestAsync(site, "GET", $"{path}/revisions/{revisionId}", users.Admin));
        var originalStyles = await AssertRenderingAsync(site, users.Admin, tree, expected);

        var edited = BlockTree.Parse(tree.ToJson());
        var attrs = JsonNode.Parse(edited.Blocks[0].Attrs!.Value.GetRawText())!.AsObject();
        attrs["layout"] = JsonNode.Parse("""{"type":"constrained","wideSize":"80%","justifyContent":"right","future":{"keep":[null,"扩展"]}}""");
        attrs["blockGap"] = null;
        attrs["customBlockGap"] = "2rem";
        edited.Blocks[0].Attrs = JsonSerializer.SerializeToElement(attrs);
        AssertBody(edited, await RequestAsync(site, "PUT", path, users.Admin, new { body = edited }));
        await AssertStoredAsync(edited);
        var editedExpected = expected.ToList();
        editedExpected[0] = new("layout-outer", "constrained", "2rem", "80%", "80%", "auto", "0", "2rem", "4px");
        await AssertRenderingAsync(site, users.Admin, edited, editedExpected);

        // 清空布局、预设和自定义间距，恢复默认流式布局和主题间距，其他扩展数据保持原值。
        attrs.Remove("layout");
        attrs.Remove("blockGap");
        attrs.Remove("customBlockGap");
        edited.Blocks[0].Attrs = JsonSerializer.SerializeToElement(attrs);
        AssertBody(edited, await RequestAsync(site, "PUT", path, users.Admin, new { body = edited }));
        await AssertStoredAsync(edited);
        editedExpected[0] = new("layout-outer", "flow", DefaultGap);
        await AssertRenderingAsync(site, users.Admin, edited, editedExpected);

        AssertBody(tree, await RequestAsync(site, "POST", $"{path}/revisions/{revisionId}/restore", users.Admin));
        await AssertStoredAsync(tree);
        AssertBody(tree, await RequestAsync(site, "GET", $"{path}/revisions/{revisionId}", users.Admin));
        Assert.Equal(originalStyles, await AssertRenderingAsync(site, users.Admin, tree, expected));
        await AssertCacheReplayAsync(site, users.Admin);

        async Task AssertStoredAsync(BlockTree value)
        {
            AssertBody(value, await RequestAsync(site, "GET", path, users.Admin));
            await using var scope = site.CreateScope();
            var stored = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, Ct);
            Assert.NotNull(stored);
            Assert.Equal(value.ToJson(), stored.Body.ToJson());
        }
    }

    private static async Task<string[]> AssertRenderingAsync(TestSite site, ClaimsPrincipal user, BlockTree tree, IReadOnlyList<Appearance> expected)
    {
        var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", user, new { tree });
        var styles = Styles(preview);
        AssertAppearances(preview.GetProperty("html").GetString()!, styles, expected);
        var single = await RequestAsync(site, "POST", "/api/v1/blocks/render", user, new { block = tree.Blocks[0] });
        var singleExpected = expected.Where(static item => item.ClassName is "layout-outer" or "layout-inner" or "layout-wide" or "layout-full").ToArray();
        AssertAppearances(single.GetProperty("html").GetString()!, Styles(single), singleExpected);
        Assert.All(Styles(single), css => Assert.Contains(css, styles));
        Assert.True(preview.GetProperty("cacheTags").ValueKind == JsonValueKind.Array);
        Assert.True(single.GetProperty("cacheTags").ValueKind == JsonValueKind.Array);

        var page = await site.SendAsync("/block-layout", Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        AssertAppearances(page.Body, styles, expected);
        using var document = new HtmlParser().ParseDocument(page.Body);
        var inlineCss = string.Concat(document.QuerySelectorAll("style").Select(static element => element.TextContent));
        foreach (var css in styles)
        {
            Assert.Contains(css, inlineCss, StringComparison.Ordinal);
            Assert.Equal(1, inlineCss.Split(css, StringSplitOptions.None).Length - 1);
        }

        var outer = Assert.Single(document.QuerySelectorAll(".layout-outer"));
        Assert.Equal("layout-anchor", outer.Id);
        Assert.Single(outer.QuerySelectorAll(":scope > .layout-inner > p + p"));
        Assert.Single(outer.QuerySelectorAll(":scope > .layout-wide.alignwide"));
        Assert.Single(outer.QuerySelectorAll(":scope > .layout-full.alignfull"));
        var stylesheet = Assert.Single(document.QuerySelectorAll("link#np-styles")).GetAttribute("href")!;
        var cssResponse = await site.SendAsync(stylesheet, Ct);
        Assert.Equal(StatusCodes.Status200OK, cssResponse.StatusCode);
        Assert.Contains("--np-style-block-gap:var(--np-spacing-roomy)", cssResponse.Body, StringComparison.Ordinal);
        Assert.Contains("--np-spacing-roomy:3rem", inlineCss + cssResponse.Body, StringComparison.Ordinal);
        Assert.Contains("margin-block-start:var(--np-parent-block-gap,var(--np-style-block-gap,1.2rem))", cssResponse.Body, StringComparison.Ordinal);
        Assert.Contains(">:first-child{--np-flow-first-child-margin:0px;margin-block-start:0}", cssResponse.Body, StringComparison.Ordinal);
        Assert.Contains(">:last-child{--np-flow-last-child-margin:0px;margin-block-end:0}", cssResponse.Body, StringComparison.Ordinal);
        Assert.Contains(".is-layout-constrained>.alignwide{max-width:var(--np-parent-wide,var(--np-layout-wide,none))}", cssResponse.Body, StringComparison.Ordinal);
        Assert.Contains("margin-left:calc(var(--np-parent-padding-left,0px)*-1)!important", cssResponse.Body, StringComparison.Ordinal);
        Assert.Contains("margin-right:calc(var(--np-parent-padding-right,0px)*-1)!important", cssResponse.Body, StringComparison.Ordinal);
        return styles;
    }

    private static void AssertAppearances(string html, IReadOnlyList<string> styles, IReadOnlyList<Appearance> expected)
    {
        Assert.Equal(styles.Count, styles.Distinct(StringComparer.Ordinal).Count());
        using var document = new HtmlParser().ParseDocument(html);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var appearance in expected)
        {
            var element = Assert.Single(document.QuerySelectorAll("." + appearance.ClassName));
            var keys = element.ClassList.Where(static name => name.StartsWith("np-layout-", StringComparison.Ordinal)).ToArray();
            if (appearance.Mode is null)
            {
                Assert.Empty(keys);
                Assert.DoesNotContain("is-layout-flow", element.ClassList);
                Assert.DoesNotContain("is-layout-constrained", element.ClassList);
                continue;
            }

            Assert.Contains("is-layout-" + appearance.Mode, element.ClassList);
            var key = Assert.Single(keys);
            var rule = Assert.Single(styles, css => css.StartsWith("." + key + ">*{", StringComparison.Ordinal));
            used.Add(rule);
            Assert.EndsWith("}", rule, StringComparison.Ordinal);
            var declarations = rule[(rule.IndexOf('{') + 1)..^1].Split(';', StringSplitOptions.RemoveEmptyEntries);
            var wanted = new List<string> { "--np-parent-block-gap:" + appearance.Gap };
            if (appearance.Gap == DefaultGap)
            {
                wanted.Add("--np-parent-flow-margin-start:initial");
                wanted.Add("--np-parent-flow-margin-end:initial");
            }
            else
            {
                wanted.Add("--np-parent-flow-margin-start:var(--np-flow-first-child-margin,var(--np-parent-block-gap))");
                wanted.Add("--np-parent-flow-margin-end:0px");
            }
            if (appearance.Mode == "constrained")
            {
                wanted.AddRange([
                    "--np-parent-content:" + appearance.Content, "--np-parent-wide:" + appearance.Wide,
                    "--np-parent-margin-left:" + appearance.Left, "--np-parent-margin-right:" + appearance.Right,
                    "--np-parent-padding-left:" + appearance.PaddingLeft, "--np-parent-padding-right:" + appearance.PaddingRight,
                ]);
            }

            Assert.Equal(wanted.Order(StringComparer.Ordinal), declarations.Order(StringComparer.Ordinal));
        }

        Assert.Equal(styles.Order(StringComparer.Ordinal), used.Order(StringComparer.Ordinal));
        Assert.Empty(document.QuerySelectorAll("[onmouseover]"));
        Assert.All(styles, static css =>
        {
            Assert.DoesNotContain("position:", css, StringComparison.Ordinal);
            Assert.DoesNotContain("dirty()", css, StringComparison.Ordinal);
        });
    }

    private static async Task AssertCacheReplayAsync(TestSite site, ClaimsPrincipal user)
    {
        var tree = BlockTree.Parse("""
            {"v":1,"blocks":[{"type":"tests/layout-cached","attrs":{"className":"cache-outer","layout":{"type":"constrained","contentSize":"700px"},"customBlockGap":"9px"},"children":[
              {"type":"core/group","attrs":{"className":"cache-inner","layout":{"type":"default"},"customBlockGap":"1rem"},"children":[
                {"type":"core/group","attrs":{"className":"cache-deep","layout":{"type":"constrained","wideSize":"80vw"},"customBlockGap":"2rem"}}]},
              {"type":"core/group","attrs":{"className":"cache-duplicate","layout":{"type":"default"},"customBlockGap":"1rem"}}]}]}
            """);
        Appearance[] expected = [new("cache-outer", "constrained", "9px", "700px", "700px"), new("cache-inner", "flow", "1rem"), new("cache-deep", "constrained", "2rem", "80vw", "80vw"), new("cache-duplicate", "flow", "1rem")];
        var before = CountingContainer.Calls;
        var cold = await RenderAsync();
        Assert.Equal(before + 1, CountingContainer.Calls);
        var warm = await RenderAsync();
        Assert.Equal(before + 1, CountingContainer.Calls);
        Assert.Equal(cold.Html, warm.Html);
        Assert.Equal(cold.Styles, warm.Styles);
        Assert.Equal(cold.CacheTags, warm.CacheTags);
        Assert.Contains("layout:cached", warm.CacheTags);
        Assert.Equal(3, warm.Styles.Count);
        AssertAppearances(warm.Html.Value, warm.Styles, expected);
        var single = await RenderAsync(single: true);
        Assert.Equal(before + 1, CountingContainer.Calls);
        Assert.Equal(warm.Styles, single.Styles);
        await using (var scope = site.CreateScope())
        {
            var legacy = await scope.ServiceProvider.GetRequiredService<IBlockRenderer>().RenderAsync(tree, cancellationToken: Ct);
            Assert.Equal(warm.Html, legacy);
            Assert.Equal(before + 1, CountingContainer.Calls);
        }

        foreach (var payload in new object[] { new { tree }, new { block = tree.Blocks[0] } })
        {
            var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", user, payload);
            Assert.Equal(warm.Styles, Styles(preview));
            AssertAppearances(preview.GetProperty("html").GetString()!, Styles(preview), expected);
        }

        // 预览绕过缓存，证明计数器能观察真实渲染，而不是一直返回相同 HTML 的假阳性。
        Assert.Equal(before + 3, CountingContainer.Calls);
        async Task<BlockRenderResult> RenderAsync(bool single = false)
        {
            await using var scope = site.CreateScope();
            var renderer = scope.ServiceProvider.GetRequiredService<IBlockRenderer>();
            return single ? await renderer.RenderBlockAsync(tree.Blocks[0], cancellationToken: Ct) : await renderer.RenderDocumentAsync(tree, cancellationToken: Ct);
        }
    }

    private static string[] Styles(JsonElement result) => result.GetProperty("styles").EnumerateArray().Select(static item => item.GetString()!).ToArray();
    private static void AssertBody(BlockTree expected, JsonElement response) => Assert.Equal(expected.ToJson(), BlockTree.Parse(response.GetProperty("body").GetRawText()).ToJson());
    private static async Task<JsonElement> RequestAsync(TestSite site, string method, string path, ClaimsPrincipal user, object? body = null, int status = StatusCodes.Status200OK)
    {
        var response = await ApiClient.SendAsync(site, method, path, body, user, cancellationToken: Ct);
        Assert.True(response.StatusCode == status, $"{method} {path} 应为 {status}，实际 {response.StatusCode}：{response.Body}");
        return ApiClient.Json(response);
    }

    private sealed record Appearance(string ClassName, string? Mode, string Gap = DefaultGap, string? Content = null, string? Wide = null,
        string Left = "auto", string Right = "auto", string PaddingLeft = "0px", string PaddingRight = "0px");

    /// <summary>通过真实清单读取布局开关，另登记一个保存嵌套布局的缓存容器。</summary>
    public sealed class LayoutPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            foreach (var (key, supports, _, _) in Capabilities)
            {
                var manifest = JsonSerializer.Serialize(new { name = "tests/layout-" + key, title = "布局能力容器", content = new { kind = "blocks" }, supports = JsonNode.Parse(supports) });
                shell.Blocks.Add(BlockManifestReader.Read(manifest, null) with { Render = BlockRender.With<GroupBlock>() });
            }

            foreach (var name in new[] { "fallback", "explicit", "grid" })
            {
                var manifest = new JsonObject
                {
                    ["name"] = "tests/layout-default-" + name,
                    ["title"] = "布局默认值容器",
                    ["content"] = new JsonObject { ["kind"] = "blocks" },
                    ["supports"] = JsonNode.Parse("""{"layout":{"default":{"type":"flex"}}}"""),
                };
                if (name == "explicit")
                    manifest["attributes"] = JsonNode.Parse("""{"layout":{"type":"object","default":{"type":"constrained"}}}""");
                if (name == "grid")
                    manifest["supports"] = JsonNode.Parse("""{"layout":{"default":{"type":"grid","minimumColumnWidth":"180px"}}}""");
                shell.Blocks.Add(BlockManifestReader.Read(manifest.ToJsonString(), null) with { Render = BlockRender.With<GroupBlock>() });
            }

            shell.Blocks.Add("tests/layout-cached", builder => builder.Title("缓存布局容器").Content(BlockContent.Blocks())
                .Supports(new BlockSupports { Layout = true, BlockGap = true }).Cache(new BlockCache()).RenderWith<CountingContainer>());
        }
    }

    /// <summary>只在缓存未命中或显式预览时增加计数，并输出全部子区块。</summary>
    public sealed class CountingContainer : BlockRenderer
    {
        private static int _calls;
        /// <summary>实际执行渲染器的次数。</summary>
        public static int Calls => Volatile.Read(ref _calls);
        /// <inheritdoc />
        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            Interlocked.Increment(ref _calls);
            context.AddCacheTag("layout:cached");
            return ValueTask.FromResult(new Html($"<section{context.Wrapper()}>{context.ChildrenHtml.Value}</section>"));
        }
    }
}
