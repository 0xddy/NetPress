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

/// <summary>一个站点串联自定义纯色的能力声明、保存重开、修订恢复、预览与主题前台输出。</summary>
public sealed class BlockColorsTests
{
    private const string TypographyStyle = "font-size:18px;font-weight:650;line-height:1.6";

    private static readonly (string Name, bool Background, bool Text)[] PluginBlocks =
    [
        ("tests/colors-enabled", true, true),
        ("tests/colors-disabled", false, false),
        ("tests/colors-background", true, false),
        ("tests/colors-text", false, true),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 自定义纯色保存重开修订预览与前台遵守能力优先级安全和旧数据兼容()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ColorsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var registry = site.Services.GetRequiredService<IBlockRegistry>();
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", users.Admin)).GetProperty("items");

        // 自定义纯色沿用既有能力；清单与 REST 均不需要新增颜色开关。
        foreach (var (name, background, text) in PluginBlocks)
        {
            var definition = registry.Find(name);
            Assert.NotNull(definition);
            Assert.Equal(background, definition.Supports.BackgroundColor);
            Assert.Equal(text, definition.Supports.TextColor);
            var supports = Assert.Single(definitions.EnumerateArray(), item => item.GetProperty("name").GetString() == name).GetProperty("supports");
            Assert.Equal(background, supports.GetProperty("backgroundColor").GetBoolean());
            Assert.Equal(text, supports.GetProperty("textColor").GetBoolean());
            Assert.False(supports.TryGetProperty("customBackgroundColor", out _));
            Assert.False(supports.TryGetProperty("customTextColor", out _));
        }

        var body = BlockTree.Parse("""
            {"v":1,"ignoredHookedBlocks":["tests/article-footer"],"blocks":[
              {"id":"lead","name":"自定义纯色导语","v":1,"type":"core/paragraph",
               "visibility":{"future":{"keep":[1,true,"扩展"]}},
               "bindings":{"subtitle":{"source":"tests/extra","args":{"key":"保留"}}},
               "ignoredHookedBlocks":["tests/after-lead"],
               "attrs":{"className":"colors-lead","text":"<strong>纯色正文</strong>",
                 "customBackgroundColor":"#A1B2C3","customTextColor":"#DDEEFF80",
                 "customFontSize":"18px","fontWeight":"650","lineHeight":"1.6",
                 "lock":{"move":true},"metadata":{"plugin":{"keep":["原值",null,3]}},
                 "futureColor":{"mode":"extension","stops":["#123",null]}}},
              {"id":"heading","type":"core/heading","attrs":{"className":"colors-heading","text":"三位颜色",
                 "customBackgroundColor":"#AbC","customTextColor":"#dEf"}},
              {"id":"list","type":"core/list","attrs":{"className":"colors-list","ordered":true,"start":3,
                 "customBackgroundColor":"#AbC0","customTextColor":"#dEf8"},"children":[
                {"id":"item","name":"透明列表项","type":"core/list-item","attrs":{"className":"colors-item","text":"透明仍有颜色属性",
                  "customBackgroundColor":"#01020300","customTextColor":"#00000000"}}]},
              {"id":"legacy","type":"core/paragraph","attrs":{"className":"colors-legacy","text":"旧预设",
                 "backgroundColor":"primary","textColor":"muted"}},
              {"id":"preset","type":"core/paragraph","attrs":{"className":"colors-preset","text":"预设覆盖自定义",
                 "backgroundColor":"primary","textColor":"muted","customBackgroundColor":"#123456","customTextColor":"#ABCDEF"}},
              {"id":"unknown","type":"core/paragraph","attrs":{"className":"colors-unknown","text":"已移除的预设仍保留类名",
                 "backgroundColor":"retired-paper-2025","textColor":"retired-ink-2025","customBackgroundColor":"#123","customTextColor":"#456"}},
              {"id":"fallback","type":"core/paragraph","attrs":{"className":"colors-fallback","text":"非法预设回退到合法自定义",
                 "backgroundColor":"primary\n","textColor":"muted\" onmouseover=\"dirty()","customBackgroundColor":"#1234","customTextColor":"#FEDCBA"}},
              {"id":"mixed-background","type":"core/paragraph","attrs":{"className":"colors-mixed-background","text":"背景预设和自定义文字",
                 "backgroundColor":"primary","customBackgroundColor":"#123","customTextColor":"#456"}},
              {"id":"mixed-text","type":"core/paragraph","attrs":{"className":"colors-mixed-text","text":"文字预设和自定义背景",
                 "textColor":"muted","customBackgroundColor":"#123","customTextColor":"#456"}},
              {"id":"text-token","type":"core/paragraph","attrs":{"className":"colors-text-token","text":"名为 text 的预设","textColor":"text"}},
              {"id":"nonstring-preset","type":"core/paragraph","attrs":{"className":"colors-nonstring-preset","text":"非字符串预设不挡自定义",
                 "backgroundColor":12,"textColor":{},"customBackgroundColor":"#0000","customTextColor":"#0000"}},
              {"id":"plain","type":"core/paragraph","attrs":{"className":"colors-plain","text":"旧正文没有颜色属性"}}
            ]}
            """);

        var appearances = new List<(string Selector, string? Style, string[] Classes)>
        {
            (".colors-lead", TypographyStyle + ";background-color:#A1B2C3;color:#DDEEFF80", ["has-background", "has-text-color"]),
            (".colors-heading", "background-color:#AbC;color:#dEf", ["has-background", "has-text-color"]),
            (".colors-list", "background-color:#AbC0;color:#dEf8", ["has-background", "has-text-color"]),
            (".colors-item", "background-color:#01020300;color:#00000000", ["has-background", "has-text-color"]),
            (".colors-legacy", null, ["has-background", "has-primary-background-color", "has-text-color", "has-muted-color"]),
            (".colors-preset", null, ["has-background", "has-primary-background-color", "has-text-color", "has-muted-color"]),
            (".colors-unknown", null, ["has-background", "has-retired-paper-2025-background-color", "has-text-color", "has-retired-ink-2025-color"]),
            (".colors-fallback", "background-color:#1234;color:#FEDCBA", ["has-background", "has-text-color"]),
            (".colors-mixed-background", "color:#456", ["has-background", "has-primary-background-color", "has-text-color"]),
            (".colors-mixed-text", "background-color:#123", ["has-background", "has-text-color", "has-muted-color"]),
            (".colors-text-token", "color:var(--np-color-text)", ["has-text-color"]),
            (".colors-nonstring-preset", "background-color:#0000;color:#0000", ["has-background", "has-text-color"]),
            (".colors-plain", null, []),
        };

        // 同一文章携带非法值，存储保留原始 JSON，两个颜色通道均不得把它们写进样式或类名。
        object?[] invalidColors =
        [
            null, "", "#12", "#12345", "#1234567", "#123456789", "#GGG", "123456", "red",
            "rgb(1,2,3)", "var(--np-color-primary)", "#123;position:fixed", "url(javascript:dirty())",
            "#123\" onmouseover=\"dirty()", "#123\n", "#123\r\n", "\n#123", " #123", "#123 ",
            123, true, new[] { "#123" }, new { color = "#123" },
        ];
        var invalidBlocks = invalidColors.Select((color, index) => new Block
        {
            Type = "core/paragraph",
            Id = $"invalid-{index}",
            Attrs = JsonSerializer.SerializeToElement(new
            {
                text = "非法颜色仍可编辑",
                className = $"colors-invalid-{index}",
                backgroundColor = (string?)null,
                textColor = (string?)null,
                customBackgroundColor = color,
                customTextColor = color,
            }),
        }).ToArray();
        body.Blocks = [.. body.Blocks, .. invalidBlocks];
        for (var index = 0; index < invalidColors.Length; index++)
        {
            appearances.Add(($".colors-invalid-{index}", null, []));
        }

        // 清单插件也通过管线 wrapper 渲染，逐项关闭能力仍完整保存隐含属性。
        foreach (var (name, background, text) in PluginBlocks)
        {
            var className = name.Replace('/', '-');
            body.Blocks = [.. body.Blocks, new Block
            {
                Type = name,
                Id = name,
                Attrs = JsonSerializer.SerializeToElement(new
                {
                    text = "插件纯色卡片",
                    className,
                    customBackgroundColor = "#ABCDEFAA",
                    customTextColor = "#654321",
                    customFontSize = "18px",
                }),
            }];
            var style = "font-size:18px";
            var classes = new List<string>();
            if (background)
            {
                style += ";background-color:#ABCDEFAA";
                classes.Add("has-background");
            }

            if (text)
            {
                style += ";color:#654321";
                classes.Add("has-text-color");
            }

            appearances.Add(("." + className, style, [.. classes]));
        }

        var created = await RequestAsync(site, "POST", "/api/v1/content/post", users.Admin,
            new { title = "自定义纯色场景", slug = "block-colors", status = "published", body }, StatusCodes.Status201Created);
        AssertBody(body, created);
        var id = created.GetProperty("id").GetInt64();
        var path = $"/api/v1/content/post/{id}";
        var reopened = await RequestAsync(site, "GET", path, users.Admin);
        AssertBody(body, reopened);
        await using (var scope = site.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, Ct);
            Assert.NotNull(stored);
            Assert.Equal(body.ToJson(), stored.Body.ToJson());
        }

        var revisions = (await RequestAsync(site, "GET", path + "/revisions", users.Admin)).GetProperty("items");
        var revisionId = Assert.Single(revisions.EnumerateArray()).GetProperty("id").GetInt64();
        AssertBody(body, await RequestAsync(site, "GET", $"{path}/revisions/{revisionId}", users.Admin));
        await AssertRenderingAsync(site, users.Admin, BlockTree.Parse(reopened.GetProperty("body").GetRawText()), appearances);

        // 清空两类颜色后再次保存重开，原排版仍在；其他区块的全透明颜色仍须输出。
        var clearedBody = BlockTree.Parse(reopened.GetProperty("body").GetRawText());
        var clearedAttrs = JsonNode.Parse(clearedBody.Blocks[0].Attrs!.Value.GetRawText())!.AsObject();
        clearedAttrs["backgroundColor"] = null;
        clearedAttrs["textColor"] = null;
        clearedAttrs["customBackgroundColor"] = null;
        clearedAttrs["customTextColor"] = null;
        clearedBody.Blocks[0].Attrs = JsonSerializer.SerializeToElement(clearedAttrs);
        AssertBody(clearedBody, await RequestAsync(site, "PUT", path, users.Admin, new { body = clearedBody }));
        var cleared = await RequestAsync(site, "GET", path, users.Admin);
        AssertBody(clearedBody, cleared);
        var coloredLead = appearances[0];
        appearances[0] = (".colors-lead", TypographyStyle, []);
        await AssertRenderingAsync(site, users.Admin, BlockTree.Parse(cleared.GetProperty("body").GetRawText()), appearances);

        // 恢复真实历史修订，复查扩展数据及颜色，并再次走预览和主题前台。
        AssertBody(body, await RequestAsync(site, "POST", $"{path}/revisions/{revisionId}/restore", users.Admin));
        var restored = await RequestAsync(site, "GET", path, users.Admin);
        AssertBody(body, restored);
        AssertBody(body, await RequestAsync(site, "GET", $"{path}/revisions/{revisionId}", users.Admin));
        appearances[0] = coloredLead;
        await AssertRenderingAsync(site, users.Admin, BlockTree.Parse(restored.GetProperty("body").GetRawText()), appearances);
    }

    private static async Task AssertRenderingAsync(TestSite site, ClaimsPrincipal user, BlockTree tree,
        IReadOnlyList<(string Selector, string? Style, string[] Classes)> appearances)
    {
        var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", user, new { tree });
        var page = await site.SendAsync("/block-colors", Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        foreach (var html in new[] { preview.GetProperty("html").GetString()!, page.Body })
        {
            using var document = new HtmlParser().ParseDocument(html);
            foreach (var (selector, style, classes) in appearances)
            {
                var element = Assert.Single(document.QuerySelectorAll(selector));
                Assert.Equal(style, element.GetAttribute("style"));
                Assert.Equal(classes.Order(StringComparer.Ordinal),
                    element.ClassList.Where(static name => name.StartsWith("has-", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            }

            Assert.Equal("<strong>纯色正文</strong>", Assert.Single(document.QuerySelectorAll("p.colors-lead")).InnerHtml);
            Assert.Equal("3", Assert.Single(document.QuerySelectorAll("ol.colors-list")).GetAttribute("start"));
            Assert.Single(document.QuerySelectorAll("ol.colors-list > li.colors-item"));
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

    /// <summary>由真实清单注册颜色能力组合，复用段落渲染器消费管线提供的包装属性。</summary>
    public sealed class ColorsPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            foreach (var (name, background, text) in PluginBlocks)
            {
                var manifest = JsonSerializer.Serialize(new
                {
                    name,
                    title = "纯色测试卡片",
                    attributes = new { text = new { type = "richtext" } },
                    content = new { kind = "inline", attribute = "text" },
                    supports = new { color = new { background, text }, typography = new { fontSize = true } },
                });
                shell.Blocks.Add(BlockManifestReader.Read(manifest, null) with { Render = BlockRender.With<ParagraphBlock>() });
            }
        }
    }
}
