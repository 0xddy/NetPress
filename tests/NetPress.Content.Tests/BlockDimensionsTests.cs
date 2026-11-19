using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>一个站点串联最小尺寸的清单能力、正文往返、修订恢复及两条渲染入口。</summary>
public sealed class BlockDimensionsTests
{
    private static readonly (string Name, string Supports, bool Height, bool Width, string? Style)[] PluginBlocks =
    [
        ("tests/dimensions-enabled", """{"dimensions":{"minHeight":true,"minWidth":true}}""", true, true, "min-height:1200px;min-width:75%"),
        ("tests/dimensions-height", """{"dimensions":{"minHeight":true}}""", true, false, "min-height:1200px"),
        ("tests/dimensions-width", """{"dimensions":{"minHeight":false,"minWidth":true}}""", false, true, "min-width:75%"),
        ("tests/dimensions-disabled", """{"dimensions":{"minHeight":false,"minWidth":false}}""", false, false, null),
        ("tests/dimensions-null", """{"dimensions":{"minHeight":null,"minWidth":null}}""", false, false, null),
        ("tests/dimensions-empty", """{"dimensions":{}}""", false, false, null),
        ("tests/dimensions-absent", "{}", false, false, null),
    ];

    private const string ExistingStyle = "font-size:18px;font-weight:650;line-height:1.6;background-color:#ABC;color:#123456;padding-top:2rem;margin-bottom:-3px";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 最小尺寸在一个站点经能力投影保存修改清空修订恢复和前台预览遵守契约()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(DimensionsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var registry = site.Services.GetRequiredService<IBlockRegistry>();
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", users.Admin)).GetProperty("items");

        // 冻结原生声明开放六类最小高度，最小宽度仅组开放；逐一核对所有核心定义及 API。
        Assert.False(new BlockSupports().MinHeight);
        Assert.False(new BlockSupports().MinWidth);
        foreach (var definition in registry.All.Where(static definition => definition.Name.StartsWith("core/", StringComparison.Ordinal)))
        {
            AssertCapabilities(definition.Name, definition.Name is "core/group" or "core/quote" or "core/pullquote" or "core/verse" or "core/cover" or "core/post-content", definition.Name == "core/group");
        }

        foreach (var (name, _, height, width, _) in PluginBlocks)
        {
            AssertCapabilities(name, height, width);
        }

        void AssertCapabilities(string name, bool height, bool width)
        {
            var definition = registry.Find(name);
            Assert.NotNull(definition);
            Assert.Equal(height, definition.Supports.MinHeight);
            Assert.Equal(width, definition.Supports.MinWidth);
            var supports = Assert.Single(definitions.EnumerateArray(), item => item.GetProperty("name").GetString() == name).GetProperty("supports");
            Assert.Equal(height, supports.GetProperty("minHeight").GetBoolean());
            Assert.Equal(width, supports.GetProperty("minWidth").GetBoolean());
            Assert.False(supports.TryGetProperty("dimensions", out _));
        }

        var body = BlockTree.Parse("""
            {"v":1,"ignoredHookedBlocks":["tests/footer"],"blocks":[
              {"id":"lead","name":"尺寸卡片","type":"tests/dimensions-enabled","v":1,
               "visibility":{"future":{"keep":[1,true,"扩展"]}},
               "bindings":{"subtitle":{"source":"tests/extra","args":{"key":"保留"}}},
               "ignoredHookedBlocks":["tests/after-lead"],
               "attrs":{"text":"<strong>尺寸正文</strong>","className":"dimensions-lead extra-dimensions","anchor":"dimensions-anchor","style":"dimensions-card",
                 "customFontSize":"18px","fontWeight":"650","lineHeight":"1.6","customBackgroundColor":"#ABC","customTextColor":"#123456",
                 "customPaddingTop":"2rem","customMarginBottom":"-3px","minHeight":"1400px","minWidth":"65vw",
                 "height":"999px","width":"999px","maxHeight":"999px","maxWidth":"999px",
                 "lock":{"move":true,"remove":true},"metadata":{"plugin":{"keep":["原值",null,3]}},"futureDimensions":{"keep":["auto",null]}}},
              {"id":"group","type":"core/group","attrs":{"className":"dimensions-group","minHeight":"1500px","minWidth":"80%"},"children":[
                {"id":"child","type":"core/paragraph","attrs":{"className":"dimensions-child","text":"组内正文","minHeight":"1200px","minWidth":"75%"}}]},
              {"id":"empty","type":"core/group","attrs":{"className":"dimensions-empty-group"}}
            ]}
            """);
        var appearances = new Dictionary<string, string?>
        {
            ["dimensions-lead"] = ExistingStyle + ";min-height:1400px;min-width:65vw",
            ["dimensions-group"] = "min-height:1500px;min-width:80%",
            ["dimensions-child"] = null,
            ["dimensions-empty-group"] = null,
        };

        void Add(string key, string type, Dictionary<string, object?> attrs, string? style)
        {
            attrs["className"] = "dimensions-" + key;
            body.Blocks = [.. body.Blocks, new Block { Id = key, Type = type, Attrs = JsonSerializer.SerializeToElement(attrs) }];
            appearances.Add("dimensions-" + key, style);
        }

        // 预期来自用户可观察的尺寸值，直接写出 CSS，不复用解析器或按实现计算合法性。
        (string Value, string Style)[] lengths =
        [
            ("0", "min-height:0;min-width:0"),
            ("1800px", "min-height:1800px;min-width:1800px"),
            (".5em", "min-height:.5em;min-width:.5em"),
            ("1.25rem", "min-height:1.25rem;min-width:1.25rem"),
            ("20vw", "min-height:20vw;min-width:20vw"),
            ("30vh", "min-height:30vh;min-width:30vh"),
            ("75%", "min-height:75%;min-width:75%"),
        ];
        for (var index = 0; index < lengths.Length; index++)
        {
            var (value, style) = lengths[index];
            Add("unit-" + index, "core/group", new() { ["minHeight"] = value, ["minWidth"] = value }, style);
        }

        object?[] invalid =
        [
            null, "", " ", "auto", "inherit", "initial", "unset", "1", "-1", "-0", "-2px", "-.5em", "+1px",
            "1PX", "1pt", "1ch", "1svh", "1e2px", "1.px", "calc(1px + 1vw)", "var(--size)",
            "url(javascript:dirty())", "1px;position:fixed", "1px\" onmouseover=\"dirty()",
            "1px\n", "1px\r\n", "\n1px", " 1px", "1px ", "1 px", "1\tpx",
            "١٢px", "１２px", 0, 12, true, new[] { "1px" }, new { value = "1px" },
        ];
        for (var index = 0; index < invalid.Length; index++)
        {
            Add("invalid-" + index, "core/group", new() { ["minHeight"] = invalid[index], ["minWidth"] = invalid[index] }, null);
        }

        Add("valid-width", "core/group", new() { ["minHeight"] = "-1px", ["minWidth"] = "2rem" }, "min-width:2rem");
        Add("valid-height", "core/group", new() { ["minHeight"] = "3vh", ["minWidth"] = new[] { "2rem" } }, "min-height:3vh");
        Add("unknown", "core/group", new() { ["height"] = "4px", ["width"] = "5px", ["maxHeight"] = "6px", ["maxWidth"] = "7px", ["futureDimensions"] = new { value = "8px" } }, null);
        foreach (var (name, _, _, _, style) in PluginBlocks)
        {
            var key = name[(name.IndexOf('/') + 1)..];
            Add(key, name, new() { ["text"] = "清单尺寸卡片", ["minHeight"] = "1200px", ["minWidth"] = "75%" }, style);
            Add(key + "-empty", name, new() { ["text"] = "未设置尺寸" }, null);
        }

        var created = await RequestAsync(site, "POST", "/api/v1/content/post", users.Admin,
            new { title = "最小尺寸完整站点", slug = "block-dimensions", status = "published", body }, StatusCodes.Status201Created);
        AssertBody(body, created);
        var id = created.GetProperty("id").GetInt64();
        var path = $"/api/v1/content/post/{id}";
        await AssertStoredAsync(site, users.Admin, path, id, body);
        var revisions = (await RequestAsync(site, "GET", path + "/revisions", users.Admin)).GetProperty("items");
        var revisionId = Assert.Single(revisions.EnumerateArray()).GetProperty("id").GetInt64();
        AssertBody(body, await RequestAsync(site, "GET", $"{path}/revisions/{revisionId}", users.Admin));
        await AssertRenderingAsync(site, users.Admin, body, appearances);

        // 同一画布修改、清空尺寸，再恢复首版；其他属性和扩展数据每次都参与完整比较。
        var originalStyle = appearances["dimensions-lead"];
        var edited = BlockTree.Parse(body.ToJson());
        var lead = JsonNode.Parse(edited.Blocks[0].Attrs!.Value.GetRawText())!.AsObject();
        lead["minHeight"] = "0";
        lead["minWidth"] = "2200px";
        edited.Blocks[0].Attrs = JsonSerializer.SerializeToElement(lead);
        appearances["dimensions-lead"] = ExistingStyle + ";min-height:0;min-width:2200px";
        await SaveAndCheckAsync();

        lead.Remove("minHeight");
        lead.Remove("minWidth");
        edited.Blocks[0].Attrs = JsonSerializer.SerializeToElement(lead);
        appearances["dimensions-lead"] = ExistingStyle;
        await SaveAndCheckAsync();

        AssertBody(body, await RequestAsync(site, "POST", $"{path}/revisions/{revisionId}/restore", users.Admin));
        await AssertStoredAsync(site, users.Admin, path, id, body);
        AssertBody(body, await RequestAsync(site, "GET", $"{path}/revisions/{revisionId}", users.Admin));
        appearances["dimensions-lead"] = originalStyle;
        await AssertRenderingAsync(site, users.Admin, body, appearances);

        async Task SaveAndCheckAsync()
        {
            AssertBody(edited, await RequestAsync(site, "PUT", path, users.Admin, new { body = edited }));
            await AssertStoredAsync(site, users.Admin, path, id, edited);
            await AssertRenderingAsync(site, users.Admin, edited, appearances);
        }
    }

    private static async Task AssertStoredAsync(TestSite site, ClaimsPrincipal user, string path, long id, BlockTree expected)
    {
        AssertBody(expected, await RequestAsync(site, "GET", path, user));
        await using var scope = site.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, Ct);
        Assert.NotNull(stored);
        Assert.Equal(expected.ToJson(), stored.Body.ToJson());
    }

    private static async Task AssertRenderingAsync(TestSite site, ClaimsPrincipal user, BlockTree tree, IReadOnlyDictionary<string, string?> appearances)
    {
        var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", user, new { tree });
        var page = await site.SendAsync("/block-dimensions", Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        foreach (var html in new[] { preview.GetProperty("html").GetString()!, page.Body })
        {
            using var document = new HtmlParser().ParseDocument(html);
            foreach (var (className, style) in appearances)
            {
                var element = Assert.Single(document.QuerySelectorAll("." + className));
                var actual = element.GetAttribute("style");
                if (style is null)
                {
                    Assert.Null(actual);
                }
                else
                {
                    Assert.NotNull(actual);
                    // CSS 顺序不是契约；仍逐条核对，额外声明、重复声明和注入都会失败。
                    Assert.Equal(style.Split(';').Order(StringComparer.Ordinal), actual.Split(';').Order(StringComparer.Ordinal));
                }
            }

            var lead = Assert.Single(document.QuerySelectorAll("p.dimensions-lead"));
            Assert.Equal("dimensions-anchor", lead.Id);
            Assert.Contains("extra-dimensions", lead.ClassList);
            Assert.Contains("is-style-dimensions-card", lead.ClassList);
            Assert.Contains("has-background", lead.ClassList);
            Assert.Contains("has-text-color", lead.ClassList);
            Assert.Equal("<strong>尺寸正文</strong>", lead.InnerHtml);
            Assert.Single(document.QuerySelectorAll(".dimensions-group > p.dimensions-child"));
            Assert.Empty(document.QuerySelectorAll("[onmouseover]"));
        }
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

    /// <summary>通过真实清单登记尺寸开关，复用段落渲染以检验通用包装和既有样式共存。</summary>
    public sealed class DimensionsPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.Registry<IBlockStyleRegistry>().AddStyle("tests/dimensions-enabled", "dimensions-card", "尺寸卡片");
            foreach (var (name, supports, _, _, _) in PluginBlocks)
            {
                var capabilities = JsonNode.Parse(supports)!.AsObject();
                capabilities["color"] = JsonNode.Parse("""{"background":true,"text":true}""");
                capabilities["typography"] = JsonNode.Parse("""{"fontSize":true,"fontWeight":true,"lineHeight":true}""");
                capabilities["spacing"] = JsonNode.Parse("""{"padding":true,"margin":["top","bottom"]}""");
                capabilities["anchor"] = true;
                var manifest = JsonSerializer.Serialize(new
                {
                    name,
                    title = "尺寸能力卡片",
                    attributes = new { text = new { type = "richtext" } },
                    content = new { kind = "inline", attribute = "text" },
                    supports = capabilities,
                });
                shell.Blocks.Add(BlockManifestReader.Read(manifest, null) with { Render = BlockRender.With<ParagraphBlock>() });
            }
        }
    }
}
