using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming.Liquid;
using NetPress.Transfer;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>一个站点集中核对阴影预设、能力、正文投影与公私迁移。</summary>
public sealed class BlockShadowTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 阴影从真实预设和清单贯穿保存预览访客及四种迁移()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ShadowPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var registry = site.Services.GetRequiredService<IBlockRegistry>();
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", users.Admin)).GetProperty("items");
        var defaults = await RequestAsync(site, "GET", "/api/v1/blocks/palette", users.Subscriber);
        var initialCss = site.Services.GetRequiredService<ThemeRuntime>().TokensCss!;

        // 通过真实设置存储覆盖默认槽，兼容 shadow 别名，并拒绝资源和多声明值。
        var settings = JsonSerializer.SerializeToElement(new
        {
            settings = new
            {
                shadow = new
                {
                    defaultPresets = true,
                    presets = new[]
                    {
                        new { slug = "deep", name = "主题深影", value = (string?)"2px 3px 8px #123456", shadow = "99px 99px #000" },
                        new { slug = "editorial", name = "编辑阴影", value = (string?)null, shadow = "inset 1px 2px 3px #abcdef" },
                        new { slug = "unsafe", name = "资源请求", value = (string?)"url(/unsafe-shadow)", shadow = "" },
                        new { slug = "declarations", name = "多条声明", value = (string?)"1px 1px #fff;color:red", shadow = "" },
                        new { slug = "Bad Slug", name = "非法槽名", value = (string?)"1px 1px #000", shadow = "" },
                    },
                },
            },
        });
        bool overlayVetoed;
        await using (var scope = site.CreateScope())
            overlayVetoed = (await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().SaveAsync("aurora", new ThemeSettings { Styles = settings }, Ct)).Vetoed;
        var overlay = await RequestAsync(site, "GET", "/api/v1/blocks/palette", users.Subscriber);

        // 隐藏默认选项时，已有正文依然能解析核心预设变量。
        var hiddenSettings = JsonSerializer.SerializeToElement(new
        {
            settings = new { shadow = new { defaultPresets = false, presets = settings.GetProperty("settings").GetProperty("shadow").GetProperty("presets") } },
        });
        bool hiddenVetoed;
        await using (var scope = site.CreateScope())
            hiddenVetoed = (await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().SaveAsync("aurora", new ThemeSettings { Styles = hiddenSettings }, Ct)).Vetoed;
        var hidden = await RequestAsync(site, "GET", "/api/v1/blocks/palette", users.Subscriber);
        var runtime = site.Services.GetRequiredService<ThemeRuntime>();
        var hiddenCss = runtime.TokensCss!;
        var servedCss = await site.SendAsync($"/_themes/_styles/{runtime.StylesHash}.css", Ct);

        var body = BlockTree.Parse("""
            {"v":1,"future":{"keep":[null,"未知"]},"blocks":[
              {"type":"core/group","id":"shadow-preset","attrs":{"className":"shadow-preset","shadow":"var:preset|shadow|deep","metadata":{"plugin":{"keep":true}}},"children":[{"type":"core/paragraph","attrs":{"text":"预设正文"}}]},
              {"type":"core/button","attrs":{"className":"shadow-custom","text":"自定义按钮","url":"/shadow-button","shadow":"inset 1px 2px 3px #abcdef"}},
              {"type":"core/group","attrs":{"className":"shadow-none","shadow":"none"}},
              {"type":"core/group","attrs":{"className":"shadow-natural","shadow":"var:preset|shadow|natural"}},
              {"type":"core/group","attrs":{"className":"shadow-resource","shadow":"url(/unsafe-shadow)"}},
              {"type":"core/group","attrs":{"className":"shadow-declarations","shadow":"1px 1px #fff;color:red"}},
              {"type":"core/group","attrs":{"className":"shadow-future","shadow":{"future":["保留",true]}}},
              {"type":"core/paragraph","attrs":{"className":"shadow-disabled","text":"未支持的段落","shadow":"var:preset|shadow|deep"}}
            ]}
            """);
        var created = await RequestAsync(site, "POST", "/api/v1/content/post", users.Admin,
            new { title = "阴影集中验收", slug = "block-shadow", status = "published", body }, StatusCodes.Status201Created);
        var reopened = await RequestAsync(site, "GET", $"/api/v1/content/post/{created.GetProperty("id").GetInt64()}", users.Admin);
        var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { tree = body });
        var pluginPreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new
        {
            tree = BlockTree.Parse("""
                {"v":1,"blocks":[
                  {"type":"tests/shadow-true","attrs":{"className":"plugin-shadow-true","shadow":"1px 2px 3px #abcdef"}},
                  {"type":"tests/shadow-object","attrs":{"className":"plugin-shadow-object","shadow":"var:preset|shadow|deep"}},
                  {"type":"tests/shadow-default","attrs":{"className":"plugin-shadow-default","shadow":"none"}}
                ]}
                """),
        });
        var page = await site.SendAsync("/block-shadow", Ct);

        await using var importScope = site.CreateScope();
        var services = importScope.ServiceProvider;
        var store = services.GetRequiredService<IContentStore>();
        var stored = (await store.GetAsync(created.GetProperty("id").GetInt64(), Ct))!;
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == "block-shadow");
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        var backup = item.Elements(wp + "postmeta").Single(meta => meta.Element(wp + "meta_key")?.Value == "_netpress_blocks").Element(wp + "meta_value")!.Value;
        var imports = new List<(bool Private, bool AllowCss, WxrImportReport Report, BlockTree Body)>();
        foreach (var usePrivate in new[] { true, false })
        {
            foreach (var allowCss in new[] { true, false })
            {
                var incoming = new XDocument(exported);
                var incomingItem = incoming.Descendants("item").Single();
                var slug = $"shadow-{usePrivate}-{allowCss}".ToLowerInvariant();
                incomingItem.Element(wp + "post_id")!.Value = "0";
                incomingItem.Element(wp + "post_name")!.Value = slug;
                if (!usePrivate)
                {
                    incomingItem.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
                    // 外站也可能直接在注释 style.shadow 中写 WordPress CSS 变量。
                    if (allowCss)
                        incomingItem.Element(content + "encoded")!.Value = markup.Replace("var:preset|shadow|deep", "var(--wp--preset--shadow--deep)", StringComparison.Ordinal);
                }
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(incoming.ToString()));
                var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(stream,
                    new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId()!.Value, AllowCustomCss = allowCss }, Ct);
                var restored = await store.FindAsync("post", slug, Ct);
                Assert.NotNull(restored);
                imports.Add((usePrivate, allowCss, report, restored.Body));
            }
        }

        // 所有站点操作完成后，集中核对默认、覆盖、隐藏与持久化边界。
        Assert.False(overlayVetoed);
        Assert.False(hiddenVetoed);
        Assert.False(new BlockSupports().Shadow);
        Assert.False(BlockSupports.None.Shadow);
        Assert.Equal(BlockShadow.Defaults, ((IThemePalette)new LegacyPalette()).Shadows);
        var enabled = new[] { "core/accordion", "core/accordion-heading", "core/accordion-item", "core/accordion-panel", "core/button", "core/column", "core/columns", "core/cover", "core/group", "core/image", "core/post-featured-image" };
        Assert.Equal(enabled.Order(StringComparer.Ordinal), registry.All.Where(static block => block.Name.StartsWith("core/", StringComparison.Ordinal) && block.Supports.Shadow).Select(static block => block.Name).Order(StringComparer.Ordinal));
        foreach (var name in registry.All.Where(static block => block.Name.StartsWith("core/", StringComparison.Ordinal)).Select(static block => block.Name).Concat(["tests/shadow-true", "tests/shadow-object", "tests/shadow-default"]))
        {
            var expected = enabled.Contains(name, StringComparer.Ordinal) || name is "tests/shadow-true" or "tests/shadow-object";
            Assert.Equal(expected, registry.Find(name)!.Supports.Shadow);
            Assert.Equal(expected, definitions.EnumerateArray().Single(value => value.GetProperty("name").GetString() == name).GetProperty("supports").GetProperty("shadow").GetBoolean());
        }
        Assert.Equal(5, defaults.GetProperty("shadows").GetArrayLength());
        foreach (var preset in BlockShadow.Defaults)
        {
            AssertPreset(defaults, preset.Slug, preset.Value);
            Assert.Contains($"--np-shadow-{preset.Slug}:{preset.Value};", initialCss, StringComparison.Ordinal);
            var value = preset.Slug == "deep" ? "2px 3px 8px #123456" : preset.Value;
            Assert.Contains($"--np-shadow-{preset.Slug}:{value};", hiddenCss, StringComparison.Ordinal);
        }
        Assert.Equal(6, overlay.GetProperty("shadows").GetArrayLength());
        Assert.Equal(2, hidden.GetProperty("shadows").GetArrayLength());
        foreach (var palette in new[] { overlay, hidden })
        {
            AssertPreset(palette, "deep", "2px 3px 8px #123456");
            AssertPreset(palette, "editorial", "inset 1px 2px 3px #abcdef");
            Assert.Equal("主题深影", palette.GetProperty("shadows").EnumerateArray().Single(value => value.GetProperty("slug").GetString() == "deep").GetProperty("name").GetString());
            Assert.DoesNotContain(palette.GetProperty("shadows").EnumerateArray(), value => value.GetProperty("slug").GetString() is "unsafe" or "declarations" or "Bad Slug");
        }
        Assert.Equal(StatusCodes.Status200OK, servedCss.StatusCode);
        Assert.Contains("--np-shadow-natural:", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-shadow", hiddenCss, StringComparison.Ordinal);
        Assert.DoesNotContain("--np-shadow-declarations:", hiddenCss, StringComparison.Ordinal);
        Assert.Equal("var(--np-shadow-deep)", BlockShadow.Css("var:preset|shadow|deep"));
        Assert.Equal("var:preset|shadow|deep", BlockShadow.Stored("var(--wp--preset--shadow--deep)"));
        Assert.Null(BlockShadow.Css("1px 1px #fff;color:red"));
        foreach (var response in new[] { created, reopened })
            Assert.Equal(body.ToJson(), BlockTree.Parse(response.GetProperty("body").GetRawText()).ToJson());
        Assert.Equal(body.ToJson(), stored.Body.ToJson());
        Assert.Equal(body.ToJson(), backup);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        foreach (var html in new[] { page.Body, preview.GetProperty("html").GetString()! })
        {
            using var document = new HtmlParser().ParseDocument(html);
            foreach (var (selector, value) in new[] { (".shadow-preset", "var(--np-shadow-deep)"), (".shadow-custom", "inset 1px 2px 3px #abcdef"), (".shadow-none", "none"), (".shadow-natural", "var(--np-shadow-natural)") })
                Assert.Contains("box-shadow:" + value, Assert.Single(document.QuerySelectorAll(selector)).GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Equal("a", document.QuerySelector(".shadow-custom")!.LocalName);
            foreach (var selector in new[] { ".shadow-resource", ".shadow-declarations", ".shadow-future", ".shadow-disabled" })
            {
                Assert.DoesNotContain("box-shadow", document.QuerySelector(selector)!.GetAttribute("style") ?? "", StringComparison.Ordinal);
            }
        }
        var start = markup.IndexOf('{', StringComparison.Ordinal);
        var end = markup.IndexOf(" -->", start, StringComparison.Ordinal);
        using var publicAttrs = JsonDocument.Parse(markup[start..end]);
        Assert.True(publicAttrs.RootElement.TryGetProperty("style", out var publicStyle) && publicStyle.TryGetProperty("shadow", out _), markup);
        Assert.Equal("var:preset|shadow|deep", publicStyle.GetProperty("shadow").GetString());
        Assert.Contains("box-shadow:var(--wp--preset--shadow--deep)", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-shadow", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("1px 1px #fff;color:red", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("np-custom-css-", markup, StringComparison.Ordinal);
        using (var pluginDocument = new HtmlParser().ParseDocument(pluginPreview.GetProperty("html").GetString()!))
        {
            Assert.Contains("box-shadow:1px 2px 3px #abcdef", pluginDocument.QuerySelector(".plugin-shadow-true")!.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("box-shadow:var(--np-shadow-deep)", pluginDocument.QuerySelector(".plugin-shadow-object")!.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.DoesNotContain("box-shadow", pluginDocument.QuerySelector(".plugin-shadow-default")!.GetAttribute("style") ?? "", StringComparison.Ordinal);
        }
        foreach (var imported in imports)
        {
            Assert.Equal(1, imported.Report.Contents);
            Assert.Empty(imported.Report.Problems);
            if (imported.Private)
                Assert.Equal(body.ToJson(), imported.Body.ToJson());
            Assert.Equal("var:preset|shadow|deep", imported.Body.Blocks[0].Attrs!.Value.GetProperty("shadow").GetString());
            Assert.Equal("inset 1px 2px 3px #abcdef", imported.Body.Blocks[1].Attrs!.Value.GetProperty("shadow").GetString());
            Assert.Equal("none", imported.Body.Blocks[2].Attrs!.Value.GetProperty("shadow").GetString());
            Assert.Equal("var:preset|shadow|natural", imported.Body.Blocks[3].Attrs!.Value.GetProperty("shadow").GetString());
        }
    }

    private static void AssertPreset(JsonElement palette, string slug, string expected) =>
        Assert.Equal(expected, palette.GetProperty("shadows").EnumerateArray().Single(value => value.GetProperty("slug").GetString() == slug).GetProperty("value").GetString());

    private static async Task<JsonElement> RequestAsync(TestSite site, string method, string path, ClaimsPrincipal user, object? body = null, int status = StatusCodes.Status200OK)
    {
        var response = await ApiClient.SendAsync(site, method, path, body, user, cancellationToken: Ct);
        Assert.True(response.StatusCode == status, $"{method} {path} 应为 {status}，实际 {response.StatusCode}：{response.Body}");
        return ApiClient.Json(response);
    }

    /// <summary>清单中的布尔、对象和缺省能力均走真实解析器。</summary>
    public sealed class ShadowPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            foreach (var manifest in new[]
            {
                """{"name":"tests/shadow-true","title":"布尔阴影","supports":{"shadow":true}}""",
                """{"name":"tests/shadow-object","title":"对象阴影","supports":{"shadow":{"presets":true}}}""",
                """{"name":"tests/shadow-default","title":"缺省阴影"}""",
            })
            {
                shell.Blocks.Add(BlockManifestReader.Read(manifest, null) with { Render = BlockRender.With<ParagraphBlock>() });
            }
        }
    }

    /// <summary>旧主题服务没有实现阴影预设时使用 SDK 的默认实现。</summary>
    private sealed class LegacyPalette : IThemePalette
    {
        public IReadOnlyList<ThemePreset> Colors => [];
        public IReadOnlyList<ThemePreset> FontSizes => [];
        public IReadOnlyList<ThemePreset> Spacing => [];
    }
}
