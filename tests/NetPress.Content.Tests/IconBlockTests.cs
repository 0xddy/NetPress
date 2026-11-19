using System.Data.Common;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Blocks.Icons;
using NetPress.Data;
using NetPress.Data.Sqlite;
using NetPress.Icons;
using NetPress.Modules.Posts;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;
using NuGet.Versioning;

namespace NetPress.Contents.Tests;

/// <summary>同站贯通安全目录、插件身份、只读 API、图标渲染及公开和私有迁移。</summary>
public sealed class IconBlockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    internal const string Sample = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" fill=\"red\"><g transform=\"translate(5 5)\"><path d=\"M1 2 L3 4 Z\" fill=\"currentColor\" fill-rule=\"evenodd\" clip-rule=\"evenodd\" /></g><polygon points=\"1,2 3,4 5,6\" /></svg>";

    [Fact]
    public async Task 图标目录安全冻结且权限筛选渲染和两种迁移保持可编辑配置()
    {
        var projected = XElement.Parse(IconSvg.Markup(Sample)!);
        Assert.Equal("svg", projected.Name.LocalName);
        Assert.Null(projected.Attribute("fill"));
        Assert.Equal(new[] { "path", "polygon" }, projected.Elements().Select(static element => element.Name.LocalName));
        Assert.Null(projected.Elements().First().Attribute("transform"));
        Assert.Null(projected.Elements().First().Attribute("clip-rule"));
        Assert.Equal("currentColor", projected.Elements().First().Attribute("fill")!.Value);
        foreach (var unsafeSvg in new[]
        {
            "<svg onload=\"alert(1)\"><script>alert(1)</script><foreignObject><div>attack</div></foreignObject><path d=\"M0 0\" fill=\"url(https://evil.example/a)\" style=\"fill:red\" href=\"https://evil.example\" /></svg>",
            "<svg xmlns:xlink=\"http://www.w3.org/1999/xlink\"><path d=\"M0 0\" xlink:href=\"https://evil.example\" unknown=\"attack\"/><path xmlns=\"urn:foreign\" d=\"M0 0\" /></svg>",
            "<svg><path d=\"M0 0\" fill=\"red;position:fixed\"/></svg>",
        })
        {
            var safe = IconSvg.Markup(unsafeSvg)!;
            Assert.NotNull(safe);
            foreach (var forbidden in new[] { "script", "foreignObject", "onload", "href", "evil.example", "style=", "url(", "urn:foreign", "unknown=", "position:" })
                Assert.DoesNotContain(forbidden, safe, StringComparison.Ordinal);
        }
        foreach (var invalid in new string?[]
        {
            null, "", "<svg>", "<path />", "<svg xmlns=\"urn:foreign\" />", new string('x', 65537),
            "<!DOCTYPE svg [<!ENTITY attack SYSTEM 'file:///never-read'>]><svg>&attack;</svg>",
            "<svg>" + string.Concat(Enumerable.Repeat("<g>", 34)) + string.Concat(Enumerable.Repeat("</g>", 34)) + "</svg>",
            "<svg>" + string.Concat(Enumerable.Repeat("<path d=\"M0 0\"/>", 1024)) + "</svg>",
            "<svg>" + string.Concat(Enumerable.Repeat("<unknown/>", 1024)) + "</svg>",
            "<svg>" + string.Concat(Enumerable.Repeat("<unknown>", 34)) + string.Concat(Enumerable.Repeat("</unknown>", 34)) + "</svg>",
        })
        {
            Assert.Null(IconSvg.Markup(invalid));
        }

        var temporary = new IconRegistry();
        var plugin = (IIconRegistry)temporary.ForPlugin(new PluginContext("test.icons", SemanticVersion.Parse("1.0.0"), "C:/never-read", false));
        Assert.Throws<ArgumentException>(() => plugin.AddCollection(new("core", "Impersonation") { PluginId = "netpress" }));
        temporary.AddCollection(new("core", "Core"));
        Assert.Throws<ArgumentException>(() => plugin.Add(new("core/attack", "Attack", Sample) { PluginId = "netpress" }));
        foreach (var invalid in new[] { "Upper", "-bad", "bad_", "a/b", new string('a', 101) })
            Assert.Throws<ArgumentException>(() => plugin.AddCollection(new(invalid, "Invalid")));
        plugin.AddCollection(new("test-icons", "Examples", "Description") { PluginId = "forged" });
        Assert.Equal("test.icons", plugin.FindCollection("test-icons")!.PluginId);
        Assert.Throws<ArgumentException>(() => plugin.AddCollection(new("test-icons", "Duplicate")));
        foreach (var invalid in new[] { "missing/icon", "test-icons/Upper", "test-icons/-bad", "test-icons/a/b", "test-icons/" + new string('a', 101) })
            Assert.Throws<ArgumentException>(() => plugin.Add(new(invalid, "Invalid", Sample)));
        Assert.Throws<ArgumentException>(() => plugin.Add(new("test-icons/invalid", "Invalid", "<script/>")));
        plugin.Add(new("test-icons/sample", "Sample", Sample) { PluginId = "forged" });
        Assert.Equal("test.icons", plugin.Find("test-icons/sample")!.PluginId);
        Assert.Throws<ArgumentException>(() => plugin.Add(new("test-icons/sample", "Duplicate", Sample)));
        Assert.Throws<NotSupportedException>(() => ((IList<IconDefinition>)plugin.All).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<IconCollectionDefinition>)plugin.Collections).Clear());
        Assert.True(plugin.Remove("test-icons/sample"));
        Assert.False(plugin.Remove("test-icons/sample"));
        plugin.Add(new("test-icons/sample", "Sample", Sample));
        Assert.True(plugin.RemoveCollection("test-icons"));
        Assert.Null(plugin.Find("test-icons/sample"));
        Assert.False(plugin.RemoveCollection("test-icons"));
        temporary.Freeze();
        Assert.Throws<InvalidOperationException>(() => plugin.AddCollection(new("closed", "Closed")));
        Assert.Throws<InvalidOperationException>(() => plugin.Add(new("core/closed", "Closed", Sample)));
        Assert.Throws<InvalidOperationException>(() => plugin.Remove("core/closed"));
        Assert.Throws<InvalidOperationException>(() => plugin.RemoveCollection("core"));

        var sql = new SqlCapture();
        await using var factory = new SiteFactory(new IconProvider(new SqliteDatabaseProvider(), sql));
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(IconScenePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var icons = services.GetRequiredService<IIconRegistry>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var contents = services.GetRequiredService<IContentStore>();
        var coreIconNames = CoreIcons.Default.All.Select(static icon => icon.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(coreIconNames, icons.All.Where(static icon => icon.Collection == "core").Select(static icon => icon.Name).Order(StringComparer.Ordinal));
        Assert.Equal(coreIconNames.Append("scene/marker").Order(StringComparer.Ordinal), icons.All.Select(static icon => icon.Name).Order(StringComparer.Ordinal));
        Assert.Equal(icons.All.Count, icons.All.Select(static icon => icon.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(2, icons.Collections.Count);
        Assert.NotEqual("forged", icons.Find("scene/marker")!.PluginId);
        Assert.Equal(icons.FindCollection("scene")!.PluginId, icons.Find("scene/marker")!.PluginId);
        Assert.Throws<InvalidOperationException>(() => icons.RemoveCollection("scene"));
        Assert.Throws<InvalidOperationException>(() => icons.Add(new("scene/late", "Late", Sample)));
        foreach (var icon in icons.All)
            Assert.Equal("svg", XElement.Parse(icon.Content).Name.LocalName);
        var definition = Assert.Single(services.GetRequiredService<IBlockRegistry>().All, static block => block.Name == "core/icon");
        Assert.True(definition.Supports.Anchor && definition.Supports.TextColor && definition.Supports.BackgroundColor && definition.Supports.Padding);
        Assert.Empty(definition.UsesContext);
        var variation = Assert.Single(definition.Variations, static item => item.IsDefault);
        Assert.Equal("core/info", variation.Attributes.GetProperty("icon").GetString());
        Assert.Equal("", (await renderer.RenderBlockAsync(new Block { Type = "core/icon" }, cancellationToken: Ct)).Html.Value);
        using (var defaultIcon = Parse((await renderer.RenderBlockAsync(new Block { Type = "core/icon", Attrs = variation.Attributes }, cancellationToken: Ct)).Html.Value))
            Assert.Single(defaultIcon.QuerySelectorAll("div.wp-block-icon > svg"));

        foreach (var path in new[] { "/api/v1/icons", "/api/v1/icons/core", "/api/v1/icons/scene/marker", "/api/v1/icon-collections", "/api/v1/icon-collections/core" })
        {
            Assert.Equal(401, (await ApiClient.GetAsync(site, path, cancellationToken: Ct)).StatusCode);
            Assert.Equal(403, (await ApiClient.GetAsync(site, path, users.Subscriber, cancellationToken: Ct)).StatusCode);
            Assert.Equal(200, (await ApiClient.GetAsync(site, path, users.Author, cancellationToken: Ct)).StatusCode);
        }
        var allResponse = await ApiClient.GetAsync(site, "/api/v1/icons?per_page=1&page=2", users.Author, cancellationToken: Ct);
        var all = ApiClient.Json(allResponse);
        Assert.Equal(JsonValueKind.Array, all.ValueKind);
        Assert.Equal(icons.All.Select(static icon => icon.Name).Order(StringComparer.Ordinal), all.EnumerateArray().Select(static icon => icon.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(allResponse.Headers.Keys, static key => key.Contains("total", StringComparison.OrdinalIgnoreCase));
        foreach (var icon in all.EnumerateArray())
        {
            Assert.Equal(new[] { "collection", "content", "label", "name" }, icon.EnumerateObject().Select(static property => property.Name).Order());
            Assert.NotEmpty(icon.GetProperty("label").GetString()!);
            Assert.StartsWith("<svg", icon.GetProperty("content").GetString(), StringComparison.Ordinal);
        }
        foreach (var path in new[] { "/api/v1/icons?collection=core", "/api/v1/icons/core" })
            Assert.Equal(coreIconNames, ApiClient.Json(await ApiClient.GetAsync(site, path, users.Author, cancellationToken: Ct)).EnumerateArray().Select(static icon => icon.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        var localized = all.EnumerateArray().First(static value => value.GetProperty("collection").GetString() == "core");
        var localizedSearch = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/icons?search=" + Uri.EscapeDataString(localized.GetProperty("label").GetString()!), users.Author, cancellationToken: Ct));
        Assert.Contains(localizedSearch.EnumerateArray(), value => value.GetProperty("name").GetString() == localized.GetProperty("name").GetString());
        var single = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/icons/scene/marker", users.Author, cancellationToken: Ct));
        Assert.Equal(icons.Find("scene/marker")!.Content, single.GetProperty("content").GetString());
        foreach (var path in new[] { "/api/v1/icons?search=SCENE/MARKER", "/api/v1/icons/scene?search=NEEDLE", "/api/v1/icons?collection=scene&search=needle" })
            Assert.Equal("scene/marker", Assert.Single(ApiClient.Json(await ApiClient.GetAsync(site, path, users.Author, cancellationToken: Ct)).EnumerateArray()).GetProperty("name").GetString());
        Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/icons?search=does-not-exist", users.Author, cancellationToken: Ct)).EnumerateArray());
        foreach (var path in new[] { "/api/v1/icons?collection=absent", "/api/v1/icons/absent", "/api/v1/icons/core/absent", "/api/v1/icon-collections/absent" })
            Assert.Equal(404, (await ApiClient.GetAsync(site, path, users.Author, cancellationToken: Ct)).StatusCode);
        var collection = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/icon-collections/scene", users.Author, cancellationToken: Ct));
        Assert.Equal(new[] { "description", "label", "slug" }, collection.EnumerateObject().Select(static property => property.Name).Order());
        Assert.Equal("Scene collection", collection.GetProperty("label").GetString());
        Assert.Equal("Plugin example", collection.GetProperty("description").GetString());
        Assert.Equal(2, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/icon-collections", users.Author, cancellationToken: Ct)).GetArrayLength());

        var native = Assert.Single(new HtmlBlockConverter().Convert("""
            <!-- wp:icon {"icon":"scene/marker","ariaLabel":"Marker & direction","anchor":"icon-scene","className":"author-icon","align":"center","rotation":-45.9,"flipHorizontal":true,"flipVertical":true,"customCss":"letter-spacing:2px","metadata":{"name":"图标迁移","future":7},"future":{"keep":true},"style":{"dimensions":{"width":"3rem","future":"dimension-kept"},"color":{"text":"#123456","background":"#abcdef","future":"color-kept"},"border":{"color":"#654321","width":"2px","style":"solid","radius":"8px"},"spacing":{"padding":{"top":"12px"},"margin":{"bottom":"14px"}},"future":{"keep":8}}} /-->
            """).Blocks);
        Assert.Equal("3rem", native.GetString("width"));
        Assert.False(native.Attrs!.Value.GetProperty("style").GetProperty("dimensions").TryGetProperty("width", out _));
        var chosen = Icon(new { icon = "core/arrow-down", anchor = "core-icon" });
        var missing = Icon(new { icon = "absent/icon", anchor = "missing-icon" });
        var empty = Icon(new { anchor = "empty-icon", metadata = new { name = "待选择" } });
        var zeroLabel = Icon(new { icon = "scene/marker", ariaLabel = "0", anchor = "zero-label" });
        var invalidAppearance = Icon(new { icon = "scene/marker", width = "url(https://evil.example)", rotation = "90" });
        sql.Commands.Clear();
        sql.Active = true;
        try
        {
            foreach (var block in new[] { native, chosen, missing, empty })
                await renderer.RenderBlockAsync(block, cancellationToken: Ct);
        }
        finally { sql.Active = false; }
        Assert.Empty(sql.Commands);
        using (var unsafeAppearance = Parse((await renderer.RenderBlockAsync(invalidAppearance, cancellationToken: Ct)).Html.Value))
        {
            var style = unsafeAppearance.QuerySelector("svg")!.GetAttribute("style") ?? "";
            Assert.DoesNotContain("width:", style, StringComparison.Ordinal);
            Assert.DoesNotContain("rotate:", style, StringComparison.Ordinal);
            Assert.DoesNotContain("evil.example", unsafeAppearance.DocumentElement.OuterHtml, StringComparison.Ordinal);
        }
        var tree = new BlockTree { Blocks = [native, chosen, missing, empty, zeroLabel] };
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "目录图标", Slug = "icon-scene", AuthorId = users.Admin.GetUserId(), Status = ContentStatus.Published, Body = tree, AllowCustomCss = true }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        var original = saved.Content!;
        var response = await site.SendAsync("/icon-scene", Ct);
        Assert.Equal(200, response.StatusCode);
        using (var page = Parse(response.Body))
        {
            Assert.Equal(3, page.QuerySelectorAll("div.np-block-icon.wp-block-icon > svg").Length);
            Assert.Null(page.QuerySelector("#missing-icon, #empty-icon"));
            AssertAppearance(page.QuerySelector("#icon-scene")!);
            var decorative = page.QuerySelector("#core-icon > svg")!;
            Assert.Equal("true", decorative.GetAttribute("aria-hidden"));
            Assert.Equal("false", decorative.GetAttribute("focusable"));
            Assert.Null(decorative.GetAttribute("role"));
            Assert.Null(decorative.GetAttribute("aria-label"));
            var zero = page.QuerySelector("#zero-label > svg")!;
            Assert.Equal("true", zero.GetAttribute("aria-hidden"));
            Assert.Null(zero.GetAttribute("aria-label"));
            Assert.DoesNotContain("width:", zero.GetAttribute("style") ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("rotate:", zero.GetAttribute("style") ?? "", StringComparison.Ordinal);
        }
        foreach (var block in tree.Blocks)
        {
            var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block, context = new { postId = original.Id, postType = "post" } }, users.Author, cancellationToken: Ct);
            Assert.Equal(200, preview.StatusCode);
            var html = ApiClient.Json(preview).GetProperty("html").GetString()!;
            if (block == missing || block == empty)
            {
                Assert.Equal("", html);
            }
            else
            {
                using var document = Parse(html);
                Assert.Single(document.QuerySelectorAll("div.wp-block-icon > svg"));
                if (block == native)
                    AssertAppearance(document.QuerySelector("#icon-scene")!);
            }
        }
        Assert.Equal(original.Body.ToJson(), (await contents.GetAsync(original.Id, Ct))!.Body.ToJson());

        // 有效宽度导入后须移除旧值；用户清除宽度时不能从残余 style 复活。
        var clearedAttrs = JsonNode.Parse(native.Attrs.Value.GetRawText())!.AsObject();
        clearedAttrs.Remove("width");
        var cleared = Icon(clearedAttrs);
        var invalidWidth = Assert.Single(new HtmlBlockConverter().Convert("""
            <!-- wp:icon {"icon":"scene/marker","style":{"dimensions":{"width":"url(https://evil.example)","future":9}}} /-->
            """).Blocks);
        Assert.Null(invalidWidth.GetString("width"));
        Assert.Equal("url(https://evil.example)", invalidWidth.Attrs!.Value.GetProperty("style").GetProperty("dimensions").GetProperty("width").GetString());
        tree = new BlockTree { Blocks = [.. tree.Blocks, cleared, invalidWidth] };
        Assert.False((await contents.SaveAsync(original.ToDraft() with { Body = tree, AllowCustomCss = true }, Ct)).Vetoed);
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var xml = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var exported = xml.Descendants("item").Single(item => item.Element(wp + "post_name")?.Value == original.Slug);
        xml.Descendants("item").Where(item => item != exported).Remove();
        var markup = exported.Element(content + "encoded")!.Value;
        Assert.Equal(7, markup.Split("/-->", StringSplitOptions.None).Length - 1);
        foreach (var runtime in new[] { "<svg", "<path", "<polygon", "np-block-icon", "\"PluginId\"", "filePath" })
            Assert.DoesNotContain(runtime, markup, StringComparison.Ordinal);
        var publicTree = new HtmlBlockConverter().Convert(markup);
        Assert.Equal("3rem", publicTree.Blocks[0].GetString("width"));
        Assert.Null(publicTree.Blocks[5].GetString("width"));
        Assert.False(publicTree.Blocks[5].Attrs!.Value.GetProperty("style").GetProperty("dimensions").TryGetProperty("width", out _));
        foreach (var keepPrivate in new[] { true, false })
        {
            var incoming = new XDocument(xml);
            var item = Assert.Single(incoming.Descendants("item"));
            if (!keepPrivate)
                item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            var slug = keepPrivate ? "icons-private-restored" : "icons-public-restored";
            item.Element(wp + "post_id")!.Value = "0";
            item.Element(wp + "post_name")!.Value = slug;
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(incoming.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId()!.Value, AllowCustomCss = true }, Ct);
            Assert.Empty(report.Problems);
            Assert.Equal(1, report.Contents);
            var restored = (await contents.FindAsync("post", slug, Ct))!;
            Assert.Equal(7, restored.Body.Blocks.Count);
            for (var index = 0; index < tree.Blocks.Count; index++)
            {
                Assert.Equal("core/icon", restored.Body.Blocks[index].Type);
                foreach (var attr in tree.Blocks[index].Attrs!.Value.EnumerateObject())
                    Assert.True(restored.Body.Blocks[index].Attrs!.Value.TryGetProperty(attr.Name, out var actual) && JsonElement.DeepEquals(attr.Value, actual), slug + ": " + index + "/" + attr.Name);
            }
            using (var document = Parse((await site.SendAsync("/" + slug, Ct)).Body))
                AssertAppearance(document.QuerySelector("#icon-scene")!);
            var changed = JsonNode.Parse(restored.Body.Blocks[0].Attrs!.Value.GetRawText())!.AsObject();
            changed["icon"] = "core/arrow-down";
            var edited = Icon(changed);
            var updated = await contents.SaveAsync(restored.ToDraft() with { Body = new BlockTree { Blocks = [edited, .. restored.Body.Blocks.Skip(1)] }, AllowCustomCss = true }, Ct);
            Assert.False(updated.Vetoed, string.Join("；", updated.Messages));
            Assert.Equal("core/arrow-down", (await contents.GetAsync(restored.Id, Ct))!.Body.Blocks[0].GetString("icon"));
            using var editedPage = Parse((await renderer.RenderBlockAsync(edited, cancellationToken: Ct)).Html.Value);
            Assert.Equal(XElement.Parse(icons.Find("core/arrow-down")!.Content).Descendants().First().Attribute("d")!.Value, editedPage.QuerySelector("svg path")!.GetAttribute("d"));
        }
    }

    private static Block Icon(object attrs) => new() { Type = "core/icon", Attrs = JsonSerializer.SerializeToElement(attrs) };
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    private static void AssertAppearance(AngleSharp.Dom.IElement outer)
    {
        Assert.Contains("author-icon", outer.ClassList);
        Assert.Contains("aligncenter", outer.ClassList);
        Assert.Contains("margin-bottom:14px", outer.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("letter-spacing:2px", outer.GetAttribute("style"), StringComparison.Ordinal);
        foreach (var declaration in new[] { "color:#123456", "background-color:#abcdef", "padding-top:12px", "border-width:2px", "width:3rem", "rotate:-45deg" })
        {
            Assert.Contains(declaration, outer.QuerySelector("svg")!.GetAttribute("style"), StringComparison.Ordinal);
            Assert.DoesNotContain(declaration, outer.GetAttribute("style") ?? "", StringComparison.Ordinal);
        }
        var svg = outer.QuerySelector("svg")!;
        Assert.Contains("is-flip-horizontal", svg.ClassList);
        Assert.Contains("is-flip-vertical", svg.ClassList);
        Assert.Equal("img", svg.GetAttribute("role"));
        Assert.Equal("Marker & direction", svg.GetAttribute("aria-label"));
        Assert.Null(svg.GetAttribute("aria-hidden"));
        Assert.Null(svg.GetAttribute("focusable"));
    }

    private sealed class IconProvider(IDatabaseProvider inner, SqlCapture capture) : IDatabaseProvider
    {
        public string Name => inner.Name;
        public IDatabaseFeatures Features => inner.Features;
        public void Configure(DbContextOptionsBuilder options, string connectionString)
        {
            inner.Configure(options, connectionString);
            options.AddInterceptors(capture);
        }
        public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, Assembly migrationsAssembly)
        {
            inner.Configure(options, connectionString, migrationsHistoryTable, migrationsAssembly);
            options.AddInterceptors(capture);
        }
        public NetPress.Plugins.IDistributedLock? CreateLock(string connectionString) => inner.CreateLock(connectionString);
    }

    private sealed class SqlCapture : DbCommandInterceptor
    {
        public bool Active { get; set; }
        public List<string> Commands { get; } = [];
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            if (Active)
                Commands.Add(command.CommandText);
            return result;
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Active)
                Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}

/// <summary>只通过 SDK 注册图标，伪造的登记插件字段不得影响归属。</summary>
public sealed class IconScenePlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Icons.AddCollection(new("scene", "Scene collection", "Plugin example") { PluginId = "forged" });
        shell.Icons.Add(new("scene/marker", "Needle marker", IconBlockTests.Sample) { PluginId = "forged" });
    }
}
