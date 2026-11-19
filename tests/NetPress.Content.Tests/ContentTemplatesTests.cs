using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Plugins;
using NetPress.Rendering;
using NetPress.Themes;

namespace NetPress.Contents.Tests;

/// <summary>
/// 主题 <c>theme.json</c> 的 <c>templates.custom</c>（16「theme.json」）：清单按内容类型给、文件不在的不算、子主题遮父主题（临时主题目录）；
/// 清单里的名字要合法且不重复，Aurora 给页面的「无标题页面」模板选了之后在模板层级里排第一（默认站点）。
/// </summary>
public sealed class ContentTemplatesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 清单按类型给且子主题遮住父主题文件不在的不算()
    {
        var themes = Path.Combine(Path.GetTempPath(), "netpress-tests", Guid.NewGuid().ToString("N"));
        CopyDirectory(Path.Combine(SiteFactory.ThemesPath, "aurora"), Path.Combine(themes, "aurora"));

        // 子主题：把父主题的 page-no-title 改名并开放给文章；再声明两个——一个没有文件（不算）、一个不给 for（所有类型都可选）
        var child = Path.Combine(themes, "kid");
        Directory.CreateDirectory(Path.Combine(child, "templates"));
        await File.WriteAllTextAsync(Path.Combine(child, "theme.json"), """
            { "id": "kid", "name": "Kid", "version": "0.1.0", "parent": "aurora",
              "templates": { "custom": [
                { "name": "page-no-title", "title": "无标题", "for": [ "post", "page" ] },
                { "name": "ghost", "title": "没有文件" },
                { "name": "wide" }, { "name": "visual", "title": "可视模板" } ] } }
            """, Ct);
        await File.WriteAllTextAsync(Path.Combine(child, "templates", "wide.liquid"), "{% layout 'base' %}<main class=\"wide\">{{ content.body }}</main>", Ct);
        const string visual = """
            {"v":1,"blocks":[{"type":"core/group","attrs":{"className":"template-layout","layout":{"type":"constrained","contentSize":"613px"}},"children":[
              {"type":"core/post-title"},{"type":"core/post-content"},
              {"type":"core/paragraph","attrs":{"text":"{{ content.title }} {% if %} 字面标记"}}]},
              {"type":"core/template-part","attrs":{"slug":"sidebar","tagName":"aside","className":"template-sidebar"}}]}
            """;
        await File.WriteAllTextAsync(Path.Combine(child, "templates", "visual.json"), visual, Ct);
        await File.WriteAllTextAsync(Path.Combine(child, "templates", "visual.liquid"), "{% layout 'base' %}<p>同层Liquid不应选中</p>", Ct);
        await File.WriteAllTextAsync(Path.Combine(themes, "aurora", "templates", "wide.json"), """{"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"父JSON不应选中"}}]}""", Ct);
        await File.WriteAllTextAsync(Path.Combine(child, "templates", "single-page.json"), """{"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"通用JSON"}}]}""", Ct);
        await File.WriteAllTextAsync(Path.Combine(child, "templates", "single-page-specific.liquid"), "{% layout 'base' %}<p>具体Liquid优先</p>", Ct);
        try
        {
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(BlockTemplateDocumentPlugin)], null, "kid", themes, Ct);
            await using var scope = site.CreateScope();
            var templates = scope.ServiceProvider.GetRequiredService<IContentTemplates>();

            // 页面：父主题的文件 + 子主题的改名；按显示名排（「无」在「wide」前面是因为比 Unicode 码位）；没给 title 的用名字
            Assert.Equal([("page-no-title", "无标题"), ("visual", "可视模板"), ("wide", "wide")], (await templates.ForTypeAsync("page", Ct)).Select(static t => (t.Name, t.Title)).OrderBy(static t => t.Name));
            Assert.Equal(["page-no-title", "visual", "wide"], (await templates.ForTypeAsync("post", Ct)).Select(static t => t.Name).OrderBy(static n => n));
            Assert.DoesNotContain(await templates.ForTypeAsync("page", Ct), static t => t.Name == "ghost");

            // 同一站点验证真实文章上下文、格式层级与已暖缓存的版本化失效。
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            foreach (var (slug, template) in new[] { ("visual-page", "visual"), ("wide-page", "wide"), ("specific", (string?)null), ("generic", (string?)null) })
            {
                var saved = await contents.SaveAsync(new ContentDraft("page") { Title = "真实页面标题", Slug = slug, Status = ContentStatus.Published, Template = template, Body = BlockTree.FromText("真实文章正文") }, Ct);
                Assert.NotNull(saved.Content);
            }

            var protectedPage = await contents.SaveAsync(new ContentDraft("page") { Title = "加密页面", Slug = "visual-protected", Status = ContentStatus.Published, Template = "visual", Password = "template-secret", Body = BlockTree.FromText("加密正文不应泄漏") }, Ct);
            Assert.NotNull(protectedPage.Content);
            var recursivePage = await contents.SaveAsync(new ContentDraft("page")
            {
                Title = "递归页面",
                Slug = "visual-recursive",
                Status = ContentStatus.Published,
                Template = "visual",
                Body = new BlockTree { Blocks = [.. BlockTree.FromText("递归正文只显示一次").Blocks, new Block { Type = "core/post-content" }] },
            }, Ct);
            Assert.NotNull(recursivePage.Content);

            var response = await site.SendAsync("/visual-page", Ct);
            Assert.Equal(200, response.StatusCode);
            using (var document = new HtmlParser().ParseDocument(response.Body))
            {
                Assert.Contains("真实页面标题", document.QuerySelector("body")!.TextContent, StringComparison.Ordinal);
                Assert.Contains("真实文章正文", document.QuerySelector(".np-post-content")!.TextContent, StringComparison.Ordinal);
                Assert.Contains("{{ content.title }} {% if %} 字面标记", document.QuerySelector("body")!.TextContent, StringComparison.Ordinal);
                Assert.NotNull(document.QuerySelector("head meta[name=template-head]"));
                Assert.NotNull(document.QuerySelector("body .template-footer"));
                Assert.Contains("template-body", document.QuerySelector("body")!.ClassList);
                Assert.NotNull(document.QuerySelector("head link#np-styles"));
                Assert.Contains("613px", string.Concat(document.QuerySelectorAll("head style").Select(static s => s.TextContent)), StringComparison.Ordinal);
                Assert.NotNull(document.QuerySelector(".template-layout.is-layout-constrained"));
                Assert.DoesNotContain("同层Liquid不应选中", response.Body, StringComparison.Ordinal);
            }

            var locked = await site.SendAsync("/visual-protected", Ct);
            Assert.Equal(200, locked.StatusCode);
            Assert.Contains("post-password-form", locked.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("加密正文不应泄漏", locked.Body, StringComparison.Ordinal);
            var recursive = await site.SendAsync("/visual-recursive", Ct);
            Assert.Equal(200, recursive.StatusCode);
            Assert.Equal(1, recursive.Body.Split("递归正文只显示一次", StringSplitOptions.None).Length - 1);

            // 同一模板树引用区域。区域更新无需改模板，同名引用回到自己时停止展开。
            var regions = scope.ServiceProvider.GetRequiredService<IRegionStore>();
            await regions.SaveAsync("kid", "sidebar", BlockTree.Parse("""
                {"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"共享侧栏内容"}},
                  {"type":"core/template-part","attrs":{"slug":"sidebar","tagName":"aside"}}]}
                """), Ct);
            using (var document = new HtmlParser().ParseDocument((await site.SendAsync("/visual-page", Ct)).Body))
            {
                var region = document.QuerySelector("aside.template-sidebar > [data-region=sidebar]");
                Assert.NotNull(region);
                Assert.Contains("共享侧栏内容", region.TextContent, StringComparison.Ordinal);
                Assert.Empty(region.QuerySelectorAll(".np-template-part"));
            }
            await regions.SaveAsync("kid", "sidebar", BlockTree.FromText("共享侧栏的新内容"), Ct);
            var updatedRegion = await site.SendAsync("/visual-page", Ct);
            Assert.Contains("共享侧栏的新内容", updatedRegion.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("共享侧栏内容", updatedRegion.Body, StringComparison.Ordinal);
            await regions.SaveAsync("kid", "footer-widgets", BlockTree.FromText("未引用的页脚区域"), Ct);
            var bodyWithPart = await contents.SaveAsync(new ContentDraft("page")
            {
                Title = "正文区域引用",
                Slug = "visual-body-part",
                Status = ContentStatus.Published,
                Template = "visual",
                Body = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/template-part","attrs":{"slug":"footer-widgets"}}]}"""),
            }, Ct);
            Assert.NotNull(bodyWithPart.Content);
            Assert.DoesNotContain("未引用的页脚区域", (await site.SendAsync("/visual-body-part", Ct)).Body, StringComparison.Ordinal);

            var wide = await site.SendAsync("/wide-page", Ct);
            Assert.Equal(200, wide.StatusCode);
            Assert.Contains("class=\"wide\"", wide.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("父JSON不应选中", wide.Body, StringComparison.Ordinal);
            Assert.Contains("具体Liquid优先", (await site.SendAsync("/specific", Ct)).Body, StringComparison.Ordinal);
            Assert.Contains("通用JSON", (await site.SendAsync("/generic", Ct)).Body, StringComparison.Ordinal);

            const string path = "templates/visual.json";
            var validator = scope.ServiceProvider.GetRequiredService<ITemplateValidator>();
            foreach (var invalid in new[] { " ", "null", "{}", "{\"v\":\"1\",\"blocks\":[]}", "{\"v\":2,\"blocks\":[]}", "{\"v\":1,\"blocks\":{}}", "{\"v\":1,\"blocks\":[null]}", "{\"v\":1,\"blocks\":[{}]}", "{\"v\":1,\"blocks\":[{\"type\":\"core/group\",\"children\":{}}]}" })
            {
                Assert.False(validator.Validate(path, invalid).IsValid);
            }

            var overrides = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            var created = await overrides.TrySaveAsync("kid", path, visual.Replace("字面标记", "初次覆盖", StringComparison.Ordinal), null, Ct);
            Assert.NotNull(created?.Override);
            Assert.Equal(0, created.Override.Version);
            Assert.Contains("初次覆盖", (await site.SendAsync("/visual-page", Ct)).Body, StringComparison.Ordinal);
            var updated = await overrides.TrySaveAsync("kid", path, visual.Replace("字面标记", "更新覆盖", StringComparison.Ordinal), 0, Ct);
            Assert.NotNull(updated?.Override);
            Assert.Equal(1, updated.Override.Version);
            Assert.Null(await overrides.TrySaveAsync("kid", path, visual.Replace("字面标记", "陈旧覆盖", StringComparison.Ordinal), 0, Ct));
            var current = await site.SendAsync("/visual-page", Ct);
            Assert.Contains("更新覆盖", current.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("陈旧覆盖", current.Body, StringComparison.Ordinal);

            // 新增的 JSON 覆盖还必须使已经选中过的 Liquid 候选缓存失效。
            var switched = await overrides.TrySaveAsync("kid", "templates/wide.json", visual, null, Ct);
            Assert.NotNull(switched?.Override);
            Assert.Contains("np-site-blocks", (await site.SendAsync("/wide-page", Ct)).Body, StringComparison.Ordinal);
            var empty = await overrides.TrySaveAsync("kid", path, "{\"v\":1,\"blocks\":[]}", 1, Ct);
            Assert.NotNull(empty?.Override);
            var emptyPage = await site.SendAsync("/visual-page", Ct);
            Assert.Equal(200, emptyPage.StatusCode);
            using var emptyDocument = new HtmlParser().ParseDocument(emptyPage.Body);
            Assert.NotNull(emptyDocument.QuerySelector("head meta[name=template-head]"));
            Assert.NotNull(emptyDocument.QuerySelector("body .template-footer"));
            Assert.Empty(emptyDocument.QuerySelector(".np-site-blocks")!.TextContent.Trim());
        }
        finally
        {
            Directory.Delete(themes, recursive: true);
        }
    }

    [Fact]
    public async Task 清单里的模板名要合法且Aurora的无标题页面模板排在层级最前()
    {
        // —— 步骤：清单里的模板名要合法且不重复 ——
        var ex = Assert.Throws<PluginManifestException>(static () => ThemeManifest.Parse("""
            { "id": "t", "name": "T", "version": "1.0.0",
              "templates": { "custom": [ { "name": "Bad Name" }, { "name": "ok" }, { "name": "ok" } ] } }
            """));
        Assert.Contains("Bad Name", ex.Message, StringComparison.Ordinal);
        Assert.Contains("重复", ex.Message, StringComparison.Ordinal);
        Assert.True(ThemeManifest.IsValidTemplateName("page-no_title2"));
        Assert.False(ThemeManifest.IsValidTemplateName("templates/x"));

        // —— 步骤：Aurora 给页面一个「无标题页面」模板，选了之后排在层级最前 ——
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using (var scope = site.CreateScope())
        {
            var templates = scope.ServiceProvider.GetRequiredService<IContentTemplates>();
            Assert.Equal([("page-no-title", "无标题页面")], (await templates.ForTypeAsync("page", Ct)).Select(static t => (t.Name, t.Title)));
            Assert.Empty(await templates.ForTypeAsync("post", Ct));

            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var saved = await contents.SaveAsync(new ContentDraft("page") { Title = "关于本站", Slug = "about", Status = ContentStatus.Published, Template = "page-no-title" }, Ct);
            Assert.Equal("page-no-title", saved.Content!.Template);
        }

        // 前台：选了的模板先于 single-page-about / single-page / single
        var page = await site.SendAsync("/about", Ct);
        Assert.Equal(200, page.StatusCode);
        Assert.Contains("entry--no-title", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<h1>关于本站</h1>", page.Body, StringComparison.Ordinal);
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
}

/// <summary>通过真实文档钩子确认区块模板外壳保留主题扩展点。</summary>
public sealed class BlockTemplateDocumentPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.FilterAsync(RenderHooks.Head, static (html, _, _) => ValueTask.FromResult(new Html(html.Value + "<meta name=\"template-head\" content=\"present\">")), id: "template-head");
        shell.Hooks.FilterAsync(RenderHooks.Footer, static (html, _, _) => ValueTask.FromResult(new Html(html.Value + "<span class=\"template-footer\"></span>")), id: "template-footer");
        shell.Hooks.Filter(RenderHooks.BodyClass, static (classes, _) => classes + " template-body", id: "template-body");
    }
}
