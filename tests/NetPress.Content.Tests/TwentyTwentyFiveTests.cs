using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Kernel.Shells;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming;
using NetPress.Theming.Liquid;

namespace NetPress.Contents.Tests;

/// <summary>默认案例主题：真实文件、页面、样板、风格和可编辑区域在同一个站点里完成闭环。</summary>
public sealed class TwentyTwentyFiveTests
{
    private const string Theme = "twentytwentyfive";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 可视模板按生效版式打开并能分配发布恢复和复位()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], null, Theme, SiteFactory.BundledThemesPath, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var visual = services.GetRequiredService<IVisualTemplateStore>();
        var settings = services.GetRequiredService<IThemeSettingsStore>();
        var palette = services.GetRequiredService<IThemePalette>();
        Assert.Equal(["small", "medium", "large", "x-large", "xx-large"], palette.FontSizes.Select(static preset => preset.Slug));
        Assert.Contains("--np-font-size-sm:", services.GetRequiredService<ThemeRuntime>().TokensCss, StringComparison.Ordinal);
        const string source = "templates/single-page.liquid";
        const string custom = "templates/custom-reading.json";
        var first = await visual.OpenAsync(source, Ct);
        Assert.NotNull(first);
        Assert.Null(first.Version);
        Assert.Equal("templates/single-page.json", first.Path);
        Assert.Equal(["header", "footer"], first.Document.Body.Blocks.Where(static block => block.Type == "core/template-part").Select(static block => block.GetString("slug")));
        Assert.Contains(first.Document.Body.Flatten(), static block => block.Type == "core/post-content");

        Assert.False((await settings.SaveAsync(Theme, new ThemeSettings { Options = JsonSerializer.SerializeToElement(new { blogLayout = "vertical" }) }, Ct)).Vetoed);
        var vertical = await visual.OpenAsync(source, Ct);
        Assert.NotNull(vertical);
        Assert.Single(vertical.Document.Body.Blocks);
        Assert.Contains(vertical.Document.Body.Flatten(), static block => block.Type == "core/columns");
        Assert.False((await settings.SaveAsync(Theme, ThemeSettings.Empty, Ct)).Vetoed);

        var document = first.Document with { Title = "Reader layout", ContentTypes = ["page"] };
        Assert.Null(await visual.OpenAsync(custom, Ct));
        Assert.DoesNotContain(await services.GetRequiredService<IContentTemplates>().ForTypeAsync("page", Ct), static template => template.Name == "custom-reading");
        var created = await visual.SaveAsync(custom, WithMarker(document, "First visual save"), null, Ct);
        Assert.NotNull(created?.Override);
        var version = new VisualEntityVersion(created.Override.Id, created.Override.Version);
        Assert.Contains(await services.GetRequiredService<IContentTemplates>().ForTypeAsync("page", Ct), static template => template.Name == "custom-reading" && template.Title == "Reader layout");
        Assert.DoesNotContain(await services.GetRequiredService<IContentTemplates>().ForTypeAsync("post", Ct), static template => template.Name == "custom-reading");

        var content = await services.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("page")
        {
            Title = "Template assignment",
            Slug = "visual-template-assignment",
            Status = ContentStatus.Published,
            Template = "custom-reading",
            Body = BlockTree.FromText("Assigned page body"),
        }, Ct);
        Assert.NotNull(content.Content);
        const string page = "/visual-template-assignment";
        var published = await site.SendAsync(page, Ct);
        Assert.Contains("First visual save", published.Body, StringComparison.Ordinal);
        Assert.Contains("Assigned page body", published.Body, StringComparison.Ordinal);
        Assert.Contains("np-twentytwentyfive", published.Body, StringComparison.Ordinal);

        var regions = services.GetRequiredService<IRegionStore>();
        var header = await regions.TrySaveAsync(Theme, "header", BlockTree.FromText("Published shared part"), null, Ct);
        Assert.NotNull(header);
        Assert.Null(await regions.TrySaveAsync(Theme, "header", BlockTree.FromText("Stale part"), null, Ct));
        Assert.Contains("Published shared part", (await site.SendAsync(page, Ct)).Body, StringComparison.Ordinal);

        var updated = await visual.SaveAsync(custom, WithMarker(document, "Second visual save"), version, Ct);
        Assert.NotNull(updated?.Override);
        Assert.Null(await visual.SaveAsync(custom, WithMarker(document, "Stale template"), version, Ct));
        var latest = new VisualEntityVersion(updated.Override.Id, updated.Override.Version);
        Assert.Equal([latest.Version, version.Version], (await visual.HistoryAsync(custom, Ct)).Select(static item => item.Version));
        Assert.Contains("Second visual save", (await site.SendAsync(page, Ct)).Body, StringComparison.Ordinal);
        var restored = await visual.RestoreAsync(custom, version.Version, latest, Ct);
        Assert.NotNull(restored?.Override);
        Assert.Contains("First visual save", (await site.SendAsync(page, Ct)).Body, StringComparison.Ordinal);
        Assert.False(await visual.ResetAsync(custom, latest, Ct));
        Assert.True(await visual.ResetAsync(custom, new(restored.Override.Id, restored.Override.Version), Ct));
        var reset = await site.SendAsync(page, Ct);
        Assert.DoesNotContain("First visual save", reset.Body, StringComparison.Ordinal);
        Assert.Contains("Assigned page body", reset.Body, StringComparison.Ordinal);
        Assert.Empty(await visual.HistoryAsync(custom, Ct));
        var recreated = await visual.SaveAsync(custom, WithMarker(document, "Recreated template"), null, Ct);
        Assert.NotNull(recreated?.Override);
        Assert.Null(await visual.SaveAsync(custom, document, version, Ct));

        static VisualTemplateDocument WithMarker(VisualTemplateDocument document, string marker) => document with
        {
            Body = new BlockTree { Blocks = [.. document.Body.Blocks, .. BlockTree.FromText(marker).Blocks] },
        };
    }

    /// <summary>安装主题的专用模板优先，移除或缺少专用模板时沿主题层级回退。</summary>
    [Fact]
    public async Task 安装主题的隐私模板与搜索索引按层级生效()
    {
        var installs = Path.GetFullPath(Path.Combine(SiteFactory.BundledThemesPath, "..", "artifacts", $"tt5-templates-{Guid.NewGuid():N}"));
        var bundled = Path.Combine(SiteFactory.BundledThemesPath, Theme);
        var installed = Path.Combine(installs, Theme, "test-version");
        const string privacyTemplate = "templates/privacy-policy.json";
        const string pageTemplate = "templates/single-page.json";
        const string searchTemplate = "templates/search.liquid";
        const string title = "Policy page";
        const string privacyHeading = "Dedicated policy layout";
        const string body = "Published policy text";
        try
        {
            foreach (var file in new[]
            {
                "theme.json", "layouts/base.liquid", "parts/header.liquid", "parts/footer.liquid",
                "templates/single-page.liquid", "templates/index.liquid", "patterns/templates/home.json",
                "patterns/templates/page.json", "patterns/templates/search.json",
            })
            {
                var target = Path.Combine(installed, file);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(bundled, file), target);
            }
            await File.WriteAllTextAsync(Path.Combine(installs, Theme, ThemeDirectory.CurrentFileName), "test-version", Ct);

            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin)], null, Theme, SiteFactory.BundledThemesPath,
                install: true, Ct, services => services.Configure<ThemingOptions>(options => options.InstallDirectory = installs));
            await using var scope = site.CreateScope();
            var services = scope.ServiceProvider;
            var runtime = services.GetRequiredService<ThemeRuntime>();
            var templates = services.GetRequiredService<ITemplateOverrideStore>();
            var visual = services.GetRequiredService<IVisualTemplateStore>();
            var page = await services.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("page")
            {
                Title = title,
                Slug = "published-policy",
                Status = ContentStatus.Published,
                Body = BlockTree.FromText(body),
            }, Ct);
            Assert.NotNull(page.Content);
            Assert.False((await templates.SaveAsync(Theme, privacyTemplate, $$$"""
                {"v":1,"blocks":[{"type":"core/group","attrs":{"tagName":"main"},"children":[
                  {"type":"core/heading","attrs":{"level":1,"text":"{{{privacyHeading}}}"}},
                  {"type":"core/post-content"}
                ]}]}
                """, Ct)).Vetoed);

            await AssertPolicyAsync(pageTemplate, title);
            await services.GetRequiredService<ISiteOptions>().SavePrivacyAsync(new PrivacySettings { PolicyPageId = page.Content.Id }, Ct);
            await AssertPolicyAsync(privacyTemplate, privacyHeading);
            Assert.True(await templates.DeleteAsync(Theme, privacyTemplate, Ct));
            await AssertPolicyAsync(pageTemplate, title);

            const string searchUrl = "/search?q=template";
            using (var fallback = await ReadAsync(searchUrl))
                Assert.Equal("Blog", Assert.Single(fallback.QuerySelectorAll("main h1")).TextContent);

            File.Copy(Path.Combine(bundled, searchTemplate), Path.Combine(installed, searchTemplate));
            runtime.Invalidate();
            using (var search = await ReadAsync(searchUrl))
                Assert.Single(search.QuerySelectorAll("main form.np-block-search"));

            Directory.Delete(Path.Combine(installs, Theme), recursive: true);
            var childSample = Path.GetFullPath(Path.Combine(SiteFactory.BundledThemesPath, "..", "samples", "TwentyTwentyFiveChild"));
            var childInstalled = Path.Combine(installs, "twentytwentyfive-child", "1.0.0");
            foreach (var file in new[] { "theme.json", "parts/footer.liquid", "locales/en.json" })
            {
                var target = Path.Combine(childInstalled, file);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(childSample, file), target);
            }
            await File.WriteAllTextAsync(Path.Combine(installs, "twentytwentyfive-child", ThemeDirectory.CurrentFileName), "1.0.0", Ct);

            var reloaded = await site.ShellHost.ReloadAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Theme = "twentytwentyfive-child" }, Ct);
            Assert.True(reloaded.Succeeded, reloaded.Error?.Message);
            await using var childScope = site.CreateScope();
            var childServices = childScope.ServiceProvider;
            var childRuntime = childServices.GetRequiredService<ThemeRuntime>();
            Assert.Equal(["twentytwentyfive-child", Theme], childRuntime.Chain.Select(static theme => theme.Id));
            Assert.Contains(".tt5-child-colophon{text-align:center}", childRuntime.StylesCss, StringComparison.Ordinal);
            Assert.Contains(".np-columns{--np-child-block-gap:var(--np-spacing-50)}", childRuntime.StylesCss, StringComparison.Ordinal);

            var childHome = await site.SendAsync("/", Ct);
            Assert.Equal(StatusCodes.Status200OK, childHome.StatusCode);
            Assert.Contains("tt5-child-colophon", childHome.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("style=\"text-align:center\"", childHome.Body, StringComparison.Ordinal);

            var childVisual = childServices.GetRequiredService<IVisualTemplateStore>();
            var childSaved = await childVisual.SaveAsync(pageTemplate, new VisualTemplateDocument(BlockTree.FromText("Child visual template"))
            {
                Frame = Theme,
                Title = "Child single page",
            }, null, Ct);
            Assert.NotNull(childSaved?.Override);
            var savedSingle = await site.SendAsync("/published-policy", Ct);
            Assert.Equal(StatusCodes.Status200OK, savedSingle.StatusCode);
            Assert.Contains("np-twentytwentyfive", savedSingle.Body, StringComparison.Ordinal);
            Assert.Contains("Child visual template", savedSingle.Body, StringComparison.Ordinal);

            async Task AssertPolicyAsync(string path, string heading)
            {
                Assert.Equal(path, (await visual.OpenForContentAsync(page.Content, false, Ct))?.Path);
                using var document = await ReadAsync("/published-policy");
                var main = Assert.Single(document.QuerySelectorAll("main"));
                Assert.Equal(heading, Assert.Single(main.QuerySelectorAll("h1")).TextContent);
                Assert.Contains(body, main.TextContent, StringComparison.Ordinal);
            }

            async Task<IHtmlDocument> ReadAsync(string path)
            {
                var response = await site.SendAsync(path, Ct);
                Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
                return new HtmlParser().ParseDocument(response.Body);
            }
        }
        finally
        {
            if (Directory.Exists(installs))
                Directory.Delete(installs, recursive: true);
        }
    }

    /// <summary>访客的跳过链接始终指向可聚焦的正文地标，并随模板发布更新。</summary>
    [Fact]
    public async Task 跳过链接随公开模板的正文地标更新()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], null, Theme, SiteFactory.BundledThemesPath, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        const string slug = "skip-link-page";
        const string bodyText = "跳过链接测试正文";
        var page = await services.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("page")
        {
            Title = "跳过链接测试页",
            Slug = slug,
            Status = ContentStatus.Published,
            Body = BlockTree.FromText(bodyText),
        }, Ct);
        Assert.NotNull(page.Content);

        var parser = new HtmlParser();
        using (var document = await ReadPageAsync())
            Assert.Contains(bodyText, AssertSkipTarget(document).TextContent, StringComparison.Ordinal);

        var templates = services.GetRequiredService<ITemplateOverrideStore>();
        const string path = "templates/single-page.json";
        const string authorAnchor = "阅读正文";
        Assert.False((await templates.SaveAsync(Theme, path, Template("main", authorAnchor), Ct)).Vetoed);
        using (var document = await ReadPageAsync())
        {
            var main = AssertSkipTarget(document);
            Assert.Equal(authorAnchor, main.Id);
            Assert.Contains(bodyText, main.TextContent, StringComparison.Ordinal);
        }

        Assert.False((await templates.SaveAsync(Theme, path, Template("main", "main"), Ct)).Vetoed);
        using (var document = await ReadPageAsync())
        {
            var main = AssertSkipTarget(document);
            Assert.Same(main, Assert.Single(document.QuerySelectorAll("#main")));
            Assert.Same(main, document.QuerySelector("div.np-template-main > main"));
        }

        Assert.False((await templates.SaveAsync(Theme, path, Template("section", authorAnchor), Ct)).Vetoed);
        using (var document = await ReadPageAsync())
        {
            Assert.Empty(document.QuerySelectorAll("main"));
            Assert.Empty(document.QuerySelectorAll("a.skip-link"));
            var section = Assert.Single(document.QuerySelectorAll("div.np-template-main > section"));
            Assert.Contains(bodyText, section.TextContent, StringComparison.Ordinal);
        }

        async Task<IHtmlDocument> ReadPageAsync()
        {
            var response = await site.SendAsync("/" + slug, Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return parser.ParseDocument(response.Body);
        }

        static IElement AssertSkipTarget(IHtmlDocument document)
        {
            var main = Assert.Single(document.QuerySelectorAll("main"));
            var href = Assert.Single(document.QuerySelectorAll("a.skip-link")).GetAttribute("href");
            Assert.NotNull(href);
            Assert.StartsWith("#", href, StringComparison.Ordinal);
            Assert.Same(main, document.GetElementById(Uri.UnescapeDataString(href[1..])));
            Assert.Equal("-1", main.GetAttribute("tabindex"));
            return main;
        }

        static string Template(string tagName, string anchor) => $$"""
            {
              "v": 1,
              "npTemplate": { "frame": "{{Theme}}" },
              "blocks": [
                {
                  "type": "core/group",
                  "attrs": { "anchor": "main", "className": "np-template-main" },
                  "children": [
                    {
                      "type": "core/group",
                      "attrs": { "tagName": "{{tagName}}", "anchor": "{{anchor}}" },
                      "children": [{ "type": "core/post-content" }]
                    }
                  ]
                }
              ]
            }
            """;
    }

    /// <summary>真实主题的正文保留流式基础字号、设备固定字号和设备字号预设。</summary>
    [Fact]
    public async Task 设备字号保留显式值而基础字号仍随主题流式缩放()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], null, Theme, SiteFactory.BundledThemesPath, Ct);
        await using var scope = site.CreateScope();
        var content = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("page")
        {
            Title = "Viewport typography",
            Slug = "viewport-typography",
            Status = ContentStatus.Published,
            Body = BlockTree.Parse("""
                {"v":1,"blocks":[
                  {"type":"core/paragraph","attrs":{"text":"设备字号","className":"viewport-custom-font","customFontSize":"20px","viewportStyles":{
                    "@tablet":{"typography":{"fontSize":"26px"}},
                    "@mobile":{"typography":{"fontSize":"34px"}}
                  }}},
                  {"type":"core/paragraph","attrs":{"text":"设备预设字号","className":"viewport-preset-font","viewportStyles":{
                    "@tablet":{"typography":{"fontSize":"35px;display:none","lineHeight":1.8}},
                    "@mobile":{"typography":{"fontSize":"var:preset|font-size|large"}}
                  }}}
                ]}
                """),
        }, Ct);
        Assert.NotNull(content.Content);

        var response = await site.SendAsync("/viewport-typography", Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Contains("np-twentytwentyfive", response.Body, StringComparison.Ordinal);
        using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(response.Body);
        var custom = Assert.Single(document.QuerySelectorAll(".np-post-content p.viewport-custom-font"));
        var preset = Assert.Single(document.QuerySelectorAll(".np-post-content p.viewport-preset-font"));
        var customClass = Assert.Single(custom.ClassList, static name => name.StartsWith("np-custom-css-", StringComparison.Ordinal));
        var presetClass = Assert.Single(preset.ClassList, static name => name.StartsWith("np-custom-css-", StringComparison.Ordinal));
        Assert.Matches(@"^font-size:clamp\(.+, 20px\)$", custom.GetAttribute("style"));

        var css = string.Join('\n', document.QuerySelectorAll("head style").Select(static style => style.TextContent));
        Assert.Contains($"@media (480px < width <= 782px){{.{customClass}{{font-size:26px!important}}}}", css, StringComparison.Ordinal);
        Assert.Contains($"@media (width <= 480px){{.{customClass}{{font-size:34px!important}}}}", css, StringComparison.Ordinal);
        Assert.Contains($"@media (480px < width <= 782px){{.{presetClass}{{line-height:1.8!important}}}}", css, StringComparison.Ordinal);
        Assert.Contains($"@media (width <= 480px){{.{presetClass}{{font-size:var(--np-font-size-large)!important}}}}", css, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 完整主题在原生页面区域和风格切换中工作()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(ApiPlugin), typeof(BlockHooksRegionTests.HookedBlocksPlugin)], null, Theme, SiteFactory.BundledThemesPath, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var post = await contents.SaveAsync(new ContentDraft("post") { Title = "A readable story", Slug = "story", Status = ContentStatus.Published, Body = BlockTree.FromText("A complete theme scene.") }, Ct);
        Assert.NotNull(post.Content);
        _ = await contents.SaveAsync(new ContentDraft("page") { Title = "About this site", Slug = "about", Status = ContentStatus.Published, Body = BlockTree.FromText("An ordinary page.") }, Ct);

        var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();
        var registry = services.GetRequiredService<IBlockRegistry>();
        var patterns = runtime.InserterPatterns();
        var assetUrls = new HashSet<string>(StringComparer.Ordinal);
        var renderer = services.GetRequiredService<IBlockRenderer>();
        Assert.Equal(113, patterns.Count);
        Assert.Equal(98, patterns.Count(p => !p.Name.StartsWith(Theme + "/parts/", StringComparison.Ordinal) && !p.Name.StartsWith(Theme + "/templates/", StringComparison.Ordinal)));
        foreach (var pattern in patterns)
        {
            foreach (var block in pattern.Content.Flatten())
                Assert.NotNull(registry.Find(block.Type));
            foreach (var url in pattern.Content.ToJson().Split('"').Where(static value => value.StartsWith("/_themes/", StringComparison.Ordinal)))
                assetUrls.Add(url);
            _ = await renderer.RenderDocumentAsync(pattern.Content, cancellationToken: Ct);
        }
        Assert.NotEmpty(assetUrls);
        foreach (var url in assetUrls)
            Assert.Equal(StatusCodes.Status200OK, (await site.SendAsync(url, Ct)).StatusCode);
        var settings = services.GetRequiredService<IThemeSettingsStore>();
        Assert.Equal(23, settings.Variations(Theme).Count);
        Assert.Equal(7, runtime.CreateThemeView().Regions.Count);
        Assert.DoesNotContain("--npe-preview-viewport-unit", runtime.TokensCss, StringComparison.Ordinal);
        Assert.DoesNotContain("Nested element rules are compiled in styles.css", runtime.StylesCss, StringComparison.Ordinal);
        Assert.Contains("@scope (.np-block-list){:scope{& li{margin-top: 0.5rem;}", runtime.StylesCss, StringComparison.Ordinal);
        var baseCanvas = await EditorStylesPipeline.BuildAsync(runtime, Ct);
        Assert.Contains(".npe-canvas :where(.np-post-content,.entry-content,", baseCanvas, StringComparison.Ordinal);
        Assert.Contains("var(--npe-preview-viewport-unit,1vw)", baseCanvas, StringComparison.Ordinal);
        Assert.Contains($"/_themes/{Theme}/{runtime.Theme!.AssetVersion}/fonts/", baseCanvas, StringComparison.Ordinal);
        Assert.DoesNotContain("/current/fonts/", baseCanvas, StringComparison.Ordinal);
        var mainCss = await File.ReadAllTextAsync(Path.Combine(SiteFactory.BundledThemesPath, Theme, "assets", "main.css"), Ct);
        Assert.DoesNotContain("/current/fonts/", mainCss, StringComparison.Ordinal);
        Assert.Contains("url(\"fonts/", mainCss, StringComparison.Ordinal);
        var validator = services.GetRequiredService<ITemplateValidator>();
        var files = services.GetRequiredService<IThemeFileCatalog>();
        foreach (var file in await files.ListAsync(Theme, Ct))
        {
            var source = await files.ReadAsync(Theme, file.Path, Ct);
            Assert.NotNull(source);
            Assert.Empty(validator.Validate(file.Path, source).Errors);
        }

        foreach (var layout in new[] { "default", "text", "photo", "news", "news-grid", "news-sidebar", "vertical" })
        {
            Assert.False((await settings.SaveAsync(Theme, new ThemeSettings { Options = JsonSerializer.SerializeToElement(new { blogLayout = layout }) }, Ct)).Vetoed);
            foreach (var path in new[] { "/", "/story", "/about", "/search?q=readable", "/missing" })
            {
                var response = await site.SendAsync(path, Ct);
                Assert.Equal(path == "/missing" ? StatusCodes.Status404NotFound : StatusCodes.Status200OK, response.StatusCode);
                Assert.Contains("np-twentytwentyfive", response.Body, StringComparison.Ordinal);
                Assert.Contains("<!doctype html>", response.Body, StringComparison.Ordinal);
                Assert.DoesNotContain("<?php", response.Body, StringComparison.Ordinal);
                if (path == "/story")
                    Assert.Contains("A complete theme scene.", response.Body, StringComparison.Ordinal);
                if (path == "/about")
                    Assert.Contains("An ordinary page.", response.Body, StringComparison.Ordinal);
            }
        }
        foreach (var variation in settings.Variations(Theme))
        {
            Assert.False((await settings.SaveAsync(Theme, new ThemeSettings { Variation = variation.Id }, Ct)).Vetoed);
            Assert.Contains("--np-color-base", runtime.TokensCss, StringComparison.Ordinal);
            Assert.DoesNotContain("var:preset|", runtime.StylesCss, StringComparison.Ordinal);
            var canvas = await EditorStylesPipeline.BuildAsync(runtime, Ct);
            Assert.Contains("@font-face", canvas, StringComparison.Ordinal);
            Assert.Contains("var(--npe-preview-viewport-unit,1vw)", canvas, StringComparison.Ordinal);
            Assert.DoesNotContain("--npe-preview-viewport-unit", runtime.TokensCss, StringComparison.Ordinal);
        }

        Assert.False((await settings.SaveAsync(Theme, new ThemeSettings
        {
            Variation = "global-08-midnight",
            Styles = JsonSerializer.SerializeToElement(new
            {
                presetVariations = new
                {
                    color = "colors-07-sunrise",
                    typography = "typography-typography-preset-1",
                },
            }),
        }, Ct)).Vetoed);
        Assert.Contains("--np-color-tt5-button-background-color:var(--np-color-accent-2)", runtime.StylesCss, StringComparison.Ordinal);
        Assert.Contains("font-family:var(--np-font-family-beiruti)", runtime.StylesCss, StringComparison.Ordinal);
        Assert.Contains(".np-columns{--np-child-block-gap:var(--np-spacing-50)}", runtime.StylesCss, StringComparison.Ordinal);

        Assert.False((await settings.SaveAsync(Theme, ThemeSettings.Empty, Ct)).Vetoed);
        var regions = services.GetRequiredService<IRegionStore>();
        await regions.SaveAsync(Theme, "header", BlockTree.FromText("Edited shared header"), Ct);
        foreach (var path in new[] { "/", "/story", "/about" })
            Assert.Contains("Edited shared header", (await site.SendAsync(path, Ct)).Body, StringComparison.Ordinal);
        Assert.True(await regions.DeleteAsync(Theme, "header", Ct));
        Assert.DoesNotContain("Edited shared header", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        using (var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument((await site.SendAsync("/story", Ct)).Body))
        {
            Assert.Single(document.QuerySelectorAll(".np-post-content .like"));
            Assert.Single(document.QuerySelectorAll(".like"));
            var css = string.Join('\n', document.QuerySelectorAll("head style").Select(static style => style.TextContent));
            var layouts = document.QuerySelectorAll("[class]").SelectMany(static element => element.ClassList)
                .Where(static name => name.StartsWith("np-layout-", StringComparison.Ordinal)).Distinct();
            Assert.NotEmpty(layouts);
            foreach (var layout in layouts)
                Assert.Contains("." + layout, css, StringComparison.Ordinal);
            Assert.DoesNotContain("<!--np-assets-", document.DocumentElement.OuterHtml, StringComparison.Ordinal);
        }

        var users = await TestUsers.CreateAsync(site, Ct);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", $"/api/v1/content/post/{post.Content.Id}/autosave",
            new { title = "Autosaved theme preview", text = "Latest unsaved theme content" }, users.Admin, cancellationToken: Ct)).StatusCode);
        var preview = await site.SendAsync(ContentPreview.Path(post.Content.Id, autosave: true), users.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        Assert.Contains("Autosaved theme preview", preview.Body, StringComparison.Ordinal);
        Assert.Contains("Latest unsaved theme content", preview.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("A complete theme scene.", preview.Body, StringComparison.Ordinal);
        Assert.Contains("A complete theme scene.", (await site.SendAsync("/story", Ct)).Body, StringComparison.Ordinal);

        var image = await site.SendAsync("/_themes/twentytwentyfive/current/images/404-image.webp", Ct);
        Assert.Equal(StatusCodes.Status200OK, image.StatusCode);
        Assert.Equal("public,no-cache", image.Headers.CacheControl);
        var cached = await site.SendAsync(new TestRequest("/_themes/twentytwentyfive/current/images/404-image.webp")
        {
            Headers = new Dictionary<string, string> { ["If-None-Match"] = image.Headers.ETag.ToString() },
        }, Ct);
        Assert.Equal(StatusCodes.Status304NotModified, cached.StatusCode);
        var missing = await site.SendAsync("/_themes/twentytwentyfive/current/theme.json", Ct);
        Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);
        await services.GetRequiredService<ShellChanges>().ActivateThemeAsync("starter", Ct);
        Assert.Equal(StatusCodes.Status200OK, (await site.SendAsync("/_themes/twentytwentyfive/current/images/404-image.webp", Ct)).StatusCode);
    }
}
