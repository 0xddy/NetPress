using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Fluid;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Data.Plugins;
using NetPress.Data.Shells;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Modules.Posts;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Samples.HelloHooks;
using NetPress.Shells;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming;
using NetPress.Theming.Liquid;
using NuGet.Versioning;

namespace NetPress.Contents.Tests;

/// <summary>主题渲染：主题目录、层叠文件提供者、模板候选与令牌编译（纯单元）；默认主题的单页渲染；首页 / 搜索 / 404 / 分页、沙箱与核心兜底；渲染钩子与模板候选钩子。</summary>
public sealed class ThemingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 导航覆盖层主题文件按子父继承且隔离越界路径与危险正文()
    {
        var root = Path.Combine(Path.GetTempPath(), "netpress-tests", $"overlay-themes-{Guid.NewGuid():N}");
        var parent = Path.Combine(root, "parent");
        var child = Path.Combine(root, "child");
        Directory.CreateDirectory(Path.Combine(parent, "parts"));
        Directory.CreateDirectory(Path.Combine(child, "parts"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(parent, "theme.json"), """
                {"id":"parent","name":"Parent","version":"1.0.0","templateParts":[
                  {"name":"main","title":"父级主菜单","area":"navigation-overlay"},
                  {"name":"inherited","title":"继承菜单","area":"navigation-overlay"},
                  {"name":"header","title":"父级覆盖层","area":"navigation-overlay"}]}
                """, Ct);
            await File.WriteAllTextAsync(Path.Combine(child, "theme.json"), """
                {"id":"child","name":"Child","version":"1.0.0","parent":"parent","templateParts":[
                  {"name":"main","title":"子级主菜单","area":"navigation-overlay"},
                  {"name":"header","title":"页头","area":"header"},
                  {"name":"missing","title":"没有文件","area":"navigation-overlay"},
                  {"name":"../escape","title":"非法路径","area":"navigation-overlay"},
                  {"name":"linked","title":"链接文件","area":"navigation-overlay"}]}
                """, Ct);
            foreach (var slug in new[] { "main", "inherited", "header" })
            {
                await File.WriteAllTextAsync(Path.Combine(parent, "parts", slug + ".html"), "<!-- wp:paragraph --><p>父级正文</p><!-- /wp:paragraph -->", Ct);
            }
            await File.WriteAllTextAsync(Path.Combine(child, "parts", "main.html"), """
                <!-- wp:group --><div class="wp-block-group">
                <!-- wp:paragraph --><p>子级正文<strong>加粗</strong><script>alert(1)</script></p><!-- /wp:paragraph -->
                <!-- wp:navigation-overlay-close {"displayMode":"text","text":"关闭"} /-->
                </div><!-- /wp:group -->
                """, Ct);
            await File.WriteAllTextAsync(Path.Combine(child, "parts", "unlisted.html"), "<!-- wp:paragraph --><p>原生别名正文</p><!-- /wp:paragraph -->", Ct);
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin)], null, "child", root, Ct);
            await using var scope = site.CreateScope();
            var files = scope.ServiceProvider.GetRequiredService<INavigationOverlayFiles>();

            var declared = await files.ListAsync("child", Ct);
            Assert.Equal(["inherited", "main"], declared.Keys);
            Assert.Equal("子级主菜单", declared["main"]);
            Assert.Equal("继承菜单", declared["inherited"]);
            var main = Assert.Single((await files.ReadAsync("child", "main", Ct))!.Blocks);
            Assert.Equal("core/group", main.Type);
            Assert.Equal("core/navigation-overlay-close", main.Children[1].Type);
            Assert.Equal("关闭", main.Children[1].GetString("text"));
            Assert.Contains("子级正文", main.Children[0].GetString("text"), StringComparison.Ordinal);
            Assert.Contains("<strong>加粗</strong>", main.Children[0].GetString("text"), StringComparison.Ordinal);
            Assert.DoesNotContain("<script", main.Children[0].GetString("text"), StringComparison.Ordinal);
            Assert.Contains("父级正文", Assert.Single((await files.ReadAsync("child", "inherited", Ct))!.Blocks).GetString("text"), StringComparison.Ordinal);
            Assert.Contains("原生别名正文", Assert.Single((await files.ReadAsync("child", "unlisted", Ct))!.Blocks).GetString("text"), StringComparison.Ordinal);
            foreach (var slug in new[] { "../theme", "..", "parts/main", "parts\\main", "/main", "C:main", "%2e%2e%2fmain", "other//main", "main.html/.." })
            {
                Assert.Null(await files.ReadAsync("child", slug, Ct));
            }
            Assert.Null(await files.ReadAsync("missing-theme", "main", Ct));
            Assert.Null(await files.ReadAsync("child", "missing", Ct));

            // 不缓存不存在或旧正文，编辑后下一次读取立即得到新文件。
            await File.WriteAllTextAsync(Path.Combine(child, "parts", "unlisted.html"), "<!-- wp:paragraph --><p>已更新</p><!-- /wp:paragraph -->", Ct);
            Assert.Contains("已更新", Assert.Single((await files.ReadAsync("child", "unlisted", Ct))!.Blocks).GetString("text"), StringComparison.Ordinal);

            // 主题文件初次保存时建立覆盖记录。持旧版本的客户端无法覆盖已经保存的修改。
            var admin = (await TestUsers.CreateAsync(site, Ct)).Admin;
            const string route = "/api/v1/admin/themes/child/navigation-overlays/main";
            var fileResponse = await ApiClient.GetAsync(site, route, admin, cancellationToken: Ct);
            Assert.Equal(200, fileResponse.StatusCode);
            Assert.Equal(0, ApiClient.Json(fileResponse).GetProperty("version").GetInt32());
            var edit = new { title = "新菜单", body = new BlockTree { Blocks = [main] }, version = 0 };
            var saved = await ApiClient.SendAsync(site, "PUT", route, edit, admin, cancellationToken: Ct);
            Assert.Equal(200, saved.StatusCode);
            Assert.True(ApiClient.Json(saved).GetProperty("version").GetInt32() > 0);
            Assert.Equal(409, (await ApiClient.SendAsync(site, "PUT", route, edit, admin, cancellationToken: Ct)).StatusCode);
            Assert.Equal(404, (await ApiClient.GetAsync(site, "/api/v1/admin/themes/parent/navigation-overlays/main", admin, cancellationToken: Ct)).StatusCode);
            var index = await ApiClient.GetAsync(site, "/api/v1/admin/themes/active/navigation-overlays", admin, cancellationToken: Ct);
            Assert.Equal(200, index.StatusCode);
            var catalog = ApiClient.Json(index).GetProperty("items").EnumerateArray().ToDictionary(
                static entry => entry.GetProperty("slug").GetString()!, static entry => entry.GetProperty("title").GetString());
            Assert.Equal("新菜单", catalog["main"]);
            Assert.Equal("继承菜单", catalog["inherited"]);
            var duplicate = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/themes/child/navigation-overlays/inherited/duplicate",
                new { version = 0, title = "继承菜单副本" }, admin, cancellationToken: Ct);
            Assert.Equal(201, duplicate.StatusCode);
            var copy = ApiClient.Json(duplicate);
            var copyRoute = "/api/v1/admin/themes/child/navigation-overlays/" + copy.GetProperty("slug").GetString();
            var copyVersion = copy.GetProperty("version").GetInt32();
            var renamed = await ApiClient.SendAsync(site, "PUT", copyRoute, new { version = copyVersion, title = "新标题", body = edit.body }, admin, cancellationToken: Ct);
            Assert.Equal(200, renamed.StatusCode);
            Assert.Equal(409, (await ApiClient.SendAsync(site, "DELETE", copyRoute + "?version=" + copyVersion, user: admin, cancellationToken: Ct)).StatusCode);
            Assert.Equal(204, (await ApiClient.SendAsync(site, "DELETE", copyRoute + "?version=" + ApiClient.Json(renamed).GetProperty("version").GetInt32(), user: admin, cancellationToken: Ct)).StatusCode);
            Assert.Equal(404, (await ApiClient.GetAsync(site, copyRoute, admin, cancellationToken: Ct)).StatusCode);
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var stored = await contents.FindAsync(NavigationOverlayTemplate.Type, NavigationOverlayTemplate.StorageSlug("child", "main"), Ct);
            Assert.NotNull(stored);
            var privateBody = new BlockTree { Blocks = [new Block { Type = "core/paragraph", Attrs = JsonSerializer.SerializeToElement(new { text = "未发布的正文" }) }] };
            Assert.False((await contents.SaveAsync(stored.ToDraft() with { Status = ContentStatus.Draft, Body = privateBody }, Ct)).Vetoed);
            var fallback = await scope.ServiceProvider.GetRequiredService<IBlockRenderer>().RenderBlockAsync(new Block
            {
                Type = "core/navigation",
                Attrs = JsonSerializer.SerializeToElement(new { overlay = "main", overlayMenu = "always" }),
            }, cancellationToken: Ct);
            Assert.Contains("子级正文", fallback.Html.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("未发布的正文", fallback.Html.Value, StringComparison.Ordinal);

            // 新建覆盖层使用当前站注册的设计副本，不复制或改写既有手工模板与共享菜单。
            var renderer = scope.ServiceProvider.GetRequiredService<IBlockRenderer>();
            var menuResult = await contents.SaveAsync(new ContentDraft(NavigationContent.Type)
            {
                Title = "保留的原菜单",
                Slug = "overlay-source-menu",
                Status = ContentStatus.Published,
                Body = new BlockTree { Blocks = [new Block { Type = "core/navigation-link", Attrs = JsonSerializer.SerializeToElement(new { label = "原菜单链接", url = "/original-menu" }) }] },
            }, Ct);
            Assert.False(menuResult.Vetoed);
            var originalMenu = menuResult.Content!;
            var originalMenuJson = originalMenu.Body.ToJson();
            var originalTemplate = (await contents.GetAsync(stored.Id, Ct))!;
            var originalTemplateJson = originalTemplate.Body.ToJson();
            var originalTemplateVersion = originalTemplate.Version;
            var pattern = Assert.Single(await scope.ServiceProvider.GetRequiredService<IBlockPatterns>().ListAsync(cancellationToken: Ct),
                static item => item.Name == "core/navigation-overlay");
            var patternJson = pattern.Content.ToJson();
            var created = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/themes/child/navigation-overlays", user: admin, cancellationToken: Ct);
            Assert.Equal(201, created.StatusCode);
            var createdRecord = ApiClient.Json(created);
            var createdSlug = createdRecord.GetProperty("slug").GetString()!;
            var createdRoute = "/api/v1/admin/themes/child/navigation-overlays/" + createdSlug;
            var createdBody = BlockTree.Parse(createdRecord.GetProperty("body").GetRawText());
            var designCopy = BlockTree.Parse(createdBody.ToJson());
            foreach (var block in designCopy.Flatten())
                block.Id = null;
            Assert.Equal(patternJson, designCopy.ToJson());
            Assert.DoesNotContain("原菜单链接", createdBody.ToJson(), StringComparison.Ordinal);
            var designedGroup = Assert.Single(createdBody.Blocks);
            Assert.Equal("core/group", designedGroup.Type);
            Assert.Equal("core/group", designedGroup.Children[0].Type);
            Assert.Equal("right", designedGroup.Children[0].Attrs!.Value.GetProperty("layout").GetProperty("justifyContent").GetString());
            Assert.Equal("core/navigation-overlay-close", Assert.Single(designedGroup.Children[0].Children).Type);
            var designedNavigation = designedGroup.Children[1];
            Assert.Equal("core/navigation", designedNavigation.Type);
            Assert.Equal("vertical", designedNavigation.Attrs!.Value.GetProperty("layout").GetProperty("orientation").GetString());
            Assert.Empty(designedNavigation.Children);
            var savedDesign = await ApiClient.SendAsync(site, "PUT", createdRoute,
                new { title = "新设计副本", body = createdBody, version = createdRecord.GetProperty("version").GetInt32() }, admin, cancellationToken: Ct);
            Assert.Equal(200, savedDesign.StatusCode);
            var reopenedDesign = await ApiClient.GetAsync(site, createdRoute, admin, cancellationToken: Ct);
            Assert.Equal(200, reopenedDesign.StatusCode);
            Assert.Equal(createdBody.ToJson(), BlockTree.Parse(ApiClient.Json(reopenedDesign).GetProperty("body").GetRawText()).ToJson());
            Assert.Equal(patternJson, pattern.Content.ToJson());
            var menuAfter = (await contents.GetAsync(originalMenu.Id, Ct))!;
            Assert.Equal(originalMenu.Version, menuAfter.Version);
            Assert.Equal(originalMenuJson, menuAfter.Body.ToJson());
            var templateAfter = (await contents.GetAsync(stored.Id, Ct))!;
            Assert.Equal(originalTemplateVersion, templateAfter.Version);
            Assert.Equal(originalTemplateJson, templateAfter.Body.ToJson());

            // 导航与列表使用同一布局，覆盖层的打开/关闭按钮与内层纵向菜单共同形成可运行初始结构。
            static Block Navigation(object attrs) => new()
            {
                Type = "core/navigation",
                Attrs = JsonSerializer.SerializeToElement(attrs),
                Children = [new Block { Type = "core/navigation-submenu", Attrs = JsonSerializer.SerializeToElement(new { label = "栏目", url = "/section" }),
                    Children = [new Block { Type = "core/navigation-link", Attrs = JsonSerializer.SerializeToElement(new { label = "子项", url = "/child" }) }] }],
            };
            var navigation = Navigation(new { overlay = createdSlug, overlayMenu = "always", layout = new { type = "flex", orientation = "vertical", justifyContent = "center" }, showSubmenuIcon = false, submenuVisibility = "hover", openSubmenusOnClick = true });
            var rendered = await renderer.RenderBlockAsync(navigation, cancellationToken: Ct);
            using var renderedDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(rendered.Html.Value);
            var outerNavigation = renderedDocument.QuerySelector("nav.np-navigation")!;
            Assert.Equal("always", outerNavigation.GetAttribute("data-np-overlay"));
            Assert.DoesNotContain("is-layout-flex", outerNavigation.ClassList);
            var list = Assert.Single(outerNavigation.Children, static element => element.LocalName == "ul");
            Assert.Contains("is-layout-flex", list.ClassList);
            Assert.Contains("is-vertical", list.ClassList);
            var layoutClass = Assert.Single(list.ClassList, static name => name.StartsWith("np-layout-", StringComparison.Ordinal));
            Assert.Contains(layoutClass, outerNavigation.ClassList);
            Assert.Contains(rendered.Styles, css => css.Contains("." + layoutClass, StringComparison.Ordinal) && css.Contains("flex-direction:column", StringComparison.Ordinal));
            var trigger = Assert.Single(outerNavigation.Children, static element => element.ClassList.Contains("np-navigation__open"));
            Assert.Equal("dialog", trigger.GetAttribute("aria-haspopup"));
            Assert.True(trigger.HasAttribute("hidden"));
            var handleRects = trigger.QuerySelectorAll("svg rect");
            Assert.Equal(2, handleRects.Length);
            Assert.Equal(["7.5", "15"], handleRects.Select(static rectangle => rectangle.GetAttribute("y")));
            Assert.All(handleRects, static rectangle =>
            {
                Assert.Equal("4", rectangle.GetAttribute("x"));
                Assert.Equal("16", rectangle.GetAttribute("width"));
                Assert.Equal("1.5", rectangle.GetAttribute("height"));
            });
            var dialog = Assert.Single(outerNavigation.Children, static element => element.LocalName == "dialog");
            Assert.Equal("true", dialog.GetAttribute("aria-modal"));
            Assert.False(dialog.HasAttribute("open"));
            Assert.Single(dialog.QuerySelectorAll("button.np-navigation__custom-close"));
            Assert.Empty(dialog.QuerySelectorAll("button.np-navigation__close, button.np-navigation__open"));
            Assert.NotNull(dialog.QuerySelector("nav[data-np-overlay='never'] > ul.is-vertical"));
            var submenuToggle = list.QuerySelector("button.np-navigation__toggle")!;
            Assert.Equal("click", submenuToggle.GetAttribute("data-trigger"));
            Assert.Equal("none", submenuToggle.GetAttribute("data-indicator"));
            var menuIcon = await renderer.RenderBlockAsync(Navigation(new
            {
                overlayMenu = "mobile",
                icon = "menu",
                hasIcon = true,
                customBlockGap = "24px",
                layout = new { type = "flex", orientation = "vertical", justifyContent = "right", flexWrap = "wrap" },
                viewportStyles = new Dictionary<string, object>
                {
                    ["@mobile"] = new
                    {
                        spacing = new { blockGap = "0px" },
                        layout = new { orientation = "horizontal", flexWrap = "nowrap", justifyContent = "left" },
                    },
                },
            }), cancellationToken: Ct);
            using var iconDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(menuIcon.Html.Value);
            var mobileNavigation = iconDocument.QuerySelector("nav")!;
            Assert.Equal("mobile", mobileNavigation.GetAttribute("data-np-overlay"));
            Assert.NotNull(iconDocument.QuerySelector("nav > ul.np-navigation__list.is-layout-flex"));
            Assert.Equal("M5 5v1.5h14V5H5zm0 7.8h14v-1.5H5v1.5zM5 19h14v-1.5H5V19z", iconDocument.QuerySelector(".np-navigation__open svg path")!.GetAttribute("d"));
            var viewportClass = Assert.Single(mobileNavigation.ClassList, static name => name.StartsWith("np-custom-css-", StringComparison.Ordinal));
            Assert.Contains("@media (width <= 480px){" +
                $".{viewportClass}>.np-navigation__list{{flex-direction:row!important;flex-wrap:nowrap!important;align-items:center!important;justify-content:flex-start!important;gap:0px!important}}" +
                $".{viewportClass}{{flex-direction:row!important;flex-wrap:nowrap!important;align-items:center!important;justify-content:flex-start!important}}" +
                $".{viewportClass}>.np-navigation__dialog>.np-navigation__list{{flex-wrap:nowrap!important;gap:0px!important;--np-navigation-overlay-align:flex-start!important}}" +
                "}", menuIcon.Styles);
            Assert.Contains(".np-navigation>.np-navigation__list.is-layout-flex{flex-grow:1}", BlockBaseCss.Css, StringComparison.Ordinal);
            Assert.Contains(".np-navigation__dialog>.np-navigation__list{display:flex;flex-direction:column;justify-content:flex-start;",
                BlockBaseCss.Css, StringComparison.Ordinal);
            Assert.Contains(":where(img[class*=wp-image-]){max-width:100%;height:auto}", BlockBaseCss.Css, StringComparison.Ordinal);
            Assert.Contains(":where(.wp-caption){max-width:100%}", BlockBaseCss.Css, StringComparison.Ordinal);
            Assert.Contains(":where(.np-post-content,.entry-content,.entry,.np-region,.np-group,.np-column,.np-block-latest-posts__post-full-content,.np-term-description,.np-comment-content,.wp-block-comment-content,.npe-doc) :where(img:not(.avatar,.comment-avatar,.np-block-avatar__image),video){max-width:100%;height:auto}",
                BlockBaseCss.Css, StringComparison.Ordinal);
            Assert.Contains(":where(.np-post-content,.entry-content,.entry,.np-region,.np-group,.np-column,.np-block-latest-posts__post-full-content,.np-term-description,.np-comment-content,.wp-block-comment-content,.npe-doc) :where(audio,iframe){max-width:100%}",
                BlockBaseCss.Css, StringComparison.Ordinal);
            foreach (var (justification, crossAxis, mainAxis) in new[]
            {
                ("right", "flex-end", "flex-end"),
                ("center", "center", "center"),
                ("space-between", "flex-start", "space-between"),
            })
            {
                var tablet = await renderer.RenderBlockAsync(Navigation(new
                {
                    overlayMenu = "mobile",
                    layout = new { type = "flex", orientation = "horizontal", justifyContent = justification },
                    viewportStyles = new Dictionary<string, object> { ["@tablet"] = new { layout = new { orientation = "vertical", flexWrap = "nowrap" } } },
                }), cancellationToken: Ct);
                using var tabletDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(tablet.Html.Value);
                var tabletNavigation = tabletDocument.QuerySelector("nav")!;
                var tabletClass = Assert.Single(tabletNavigation.ClassList, static name => name.StartsWith("np-custom-css-", StringComparison.Ordinal));
                var layoutDeclarations = $"flex-direction:column!important;flex-wrap:nowrap!important;align-items:{crossAxis}!important;justify-content:{mainAxis}!important";
                Assert.Contains("@media (480px < width <= 782px){" +
                    $".{tabletClass}>.np-navigation__list{{{layoutDeclarations}}}" +
                    $".{tabletClass}{{{layoutDeclarations}}}" +
                    $".{tabletClass}>.np-navigation__dialog>.np-navigation__list{{flex-wrap:nowrap!important}}" +
                    "}", tablet.Styles);
            }
            var textTrigger = await renderer.RenderBlockAsync(Navigation(new { overlayMenu = "always", hasIcon = false }), cancellationToken: Ct);
            using var textDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(textTrigger.Html.Value);
            var textButton = textDocument.QuerySelector(".np-navigation__open")!;
            Assert.Null(textButton.QuerySelector("svg"));
            Assert.Equal(scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer>()["Navigation.Menu"].Value, textButton.TextContent);
            Assert.NotEqual("Navigation.Menu", textButton.TextContent);
            var never = await renderer.RenderBlockAsync(Navigation(new { overlayMenu = "never", submenuVisibility = "always" }), cancellationToken: Ct);
            using var neverDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(never.Html.Value);
            Assert.Null(neverDocument.QuerySelector(".np-navigation__open, dialog, .np-navigation__toggle"));
            var legacyHover = await renderer.RenderBlockAsync(Navigation(new { overlayMenu = "never", submenuVisibility = "click", openSubmenusOnClick = false }), cancellationToken: Ct);
            using var hoverDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(legacyHover.Html.Value);
            Assert.Null(hoverDocument.QuerySelector(".np-navigation__toggle")!.GetAttribute("data-trigger"));
            Assert.Null(hoverDocument.QuerySelector(".np-navigation__toggle")!.GetAttribute("data-indicator"));

            // 在部件工作台清除覆盖后，原 slug 重新读取继承的主题文件，已删除的内容修订随记录清理。
            const string parts = "/api/v1/admin/template-workbench/parts/";
            const string inherited = parts + "inherited";
            var csrf = await ApiClient.GetAsync(site, "/api/v1/account/csrf", admin, cancellationToken: Ct);
            Assert.Equal(200, csrf.StatusCode);
            var csrfHeaders = ApiClient.Headers(("Accept", "application/json"), ("Cookie", ApiClient.Cookie(csrf, "np_csrf")),
                ("X-CSRF-Token", ApiClient.Json(csrf).GetProperty("token").GetString()!));
            var firstEdit = await ApiClient.SendAsync(site, "PUT", inherited, new { body = BlockTree.FromText("覆盖层初次保存") }, admin, csrfHeaders, Ct);
            Assert.Equal(200, firstEdit.StatusCode);
            var secondEdit = await ApiClient.SendAsync(site, "PUT", inherited,
                new { body = BlockTree.FromText("覆盖层再次保存"), entityVersion = ApiClient.Json(firstEdit).GetProperty("entityVersion") }, admin, csrfHeaders, Ct);
            Assert.Equal(200, secondEdit.StatusCode);
            var expected = ApiClient.Json(secondEdit).GetProperty("entityVersion");
            var expectedId = expected.GetProperty("id");
            var expectedVersion = expected.GetProperty("version");
            Assert.True(await contents.CountRevisionsAsync(expectedId.GetInt64(), Ct) > 0);

            var reset = await site.SendAsync(new TestRequest(parts + "action")
            {
                Method = "POST",
                User = admin,
                Headers = csrfHeaders,
                ContentType = "application/x-www-form-urlencoded",
                Body = $"operation=reset&slug=inherited&expectedId={expectedId.GetRawText()}&expectedVersion={expectedVersion.GetRawText()}",
            }, Ct);
            Assert.Equal(204, reset.StatusCode);
            var resetPart = await ApiClient.GetAsync(site, inherited, admin, cancellationToken: Ct);
            Assert.Equal(200, resetPart.StatusCode);
            Assert.Contains("父级正文", ApiClient.Json(resetPart).GetProperty("body").GetRawText(), StringComparison.Ordinal);
            Assert.Equal(JsonValueKind.Null, ApiClient.Json(resetPart).GetProperty("entityVersion").ValueKind);
            Assert.Equal(0, await contents.CountRevisionsAsync(expectedId.GetInt64(), Ct));

            // 没有 Transfer 时依然能通过 DI 验证并列出目录，正文不会绕过解析和清洗。
            var services = new ServiceCollection();
            services.AddSingleton(site.Shell.Services.GetRequiredService<ThemeDirectory>());
            services.AddScoped<INavigationOverlayFiles, NavigationOverlayFiles>();
            await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
            await using var noTransfer = provider.CreateAsyncScope();
            var optional = noTransfer.ServiceProvider.GetRequiredService<INavigationOverlayFiles>();
            Assert.Equal(declared, await optional.ListAsync("child", Ct));
            Assert.Null(await optional.ReadAsync("child", "main", Ct));

            // 支持无特权符号链接的平台同时验证文件和 parts 目录都不会跳出主题。
            var linked = Path.Combine(child, "parts", "linked.html");
            try
            {
                File.CreateSymbolicLink(linked, Path.Combine(parent, "parts", "main.html"));
            }
            catch (Exception ex) when (OperatingSystem.IsWindows() && ex is UnauthorizedAccessException or IOException)
            {
                return; // Windows 未授予创建符号链接权限，保留上面完整站点场景的验证。
            }
            Assert.Null(await files.ReadAsync("child", "linked", Ct));
            Assert.DoesNotContain("linked", (await files.ListAsync("child", Ct)).Keys);
            File.Delete(linked);
            Directory.CreateSymbolicLink(Path.Combine(child, "parts-link"), Path.Combine(parent, "parts"));
            Directory.Move(Path.Combine(child, "parts"), Path.Combine(child, "parts-original"));
            Directory.Move(Path.Combine(child, "parts-link"), Path.Combine(child, "parts"));
            Assert.Null(await files.ReadAsync("child", "unlisted", Ct));
            Assert.Contains("父级正文", Assert.Single((await files.ReadAsync("child", "main", Ct))!.Blocks).GetString("text"), StringComparison.Ordinal);
            Directory.Delete(Path.Combine(child, "parts"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task 主题目录层叠文件提供者模板候选与令牌编译()
    {
        // —— 步骤：主题目录解析主题链 ——
        var directory = new ThemeDirectory(Options.Create(new ThemingOptions { Path = SiteFactory.ThemesPath }));

        var aurora = directory.Find("aurora");
        Assert.NotNull(aurora);
        Assert.Equal("Aurora", aurora.Manifest.Name);
        Assert.Equal(["primary", "footer"], aurora.Manifest.Menus.Keys);
        Assert.Null(directory.Find("missing"));
        Assert.Null(directory.Find("../etc"));
        Assert.Equal(["aurora", "starter"], directory.List().Select(static t => t.Id));
        Assert.Equal(["aurora"], directory.ResolveChain("aurora").Select(static t => t.Id));
        Assert.Empty(directory.ResolveChain("missing"));

        // —— 步骤：层叠文件提供者按层命中并缓存快照 ——
        var starter = new PhysicalFileProvider(directory.Find("starter")!.Directory);
        var auroraFiles = new PhysicalFileProvider(aurora.Directory);
        var core = new EmbeddedTemplateProvider();
        var files = new LayeredFileProvider(cacheLookups: true, [starter, auroraFiles, core]);

        Assert.Equal(0, files.LayerOf("templates/index.liquid"));
        Assert.Equal(1, files.LayerOf("templates/single.liquid"));
        Assert.Equal(2, files.LayerOf("templates/search.liquid"));
        Assert.Equal(-1, files.LayerOf("templates/nope.liquid"));
        Assert.True(files.GetFileInfo("layouts\\base.liquid").Exists);
        Assert.Contains("templates/404.liquid", core.Paths);
        Assert.False(files.GetFileInfo("templates/nope.liquid").Exists);

        // —— 步骤：失效前已捕获的旧文件允许返回，但迟到加载不能写回新缓存 ——
        var changingFiles = new ControlledTemplateFiles("templates/changing.liquid");
        changingFiles.Set("templates/changing.liquid", "旧模板");
        var changingLayer = new LayeredFileProvider(cacheLookups: true, [changingFiles]);
        var oldLookup = Task.Run(() => changingLayer.GetFileInfo("templates/changing.liquid"), Ct);
        try
        {
            await changingFiles.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            changingFiles.Set("templates/changing.liquid", "新模板");
            changingLayer.Invalidate();
        }
        finally
        {
            changingFiles.Release();
        }

        using (var oldReader = new StreamReader((await oldLookup.WaitAsync(TimeSpan.FromSeconds(10), Ct)).CreateReadStream()))
        {
            Assert.Equal("旧模板", await oldReader.ReadToEndAsync(Ct));
        }
        using (var newReader = new StreamReader(changingLayer.GetFileInfo("templates/changing.liquid").CreateReadStream()))
        {
            Assert.Equal("新模板", await newReader.ReadToEndAsync(Ct));
        }

        // —— 步骤：扁平提供者上的旧 JSON 缺失计算不能污染失效后的候选缓存 ——
        var changingCandidates = new ControlledTemplateFiles("templates/changing.json");
        changingCandidates.Set("templates/changing.liquid", "旧 Liquid");
        var changingResolver = new TemplateResolver(changingCandidates);
        var oldResolution = Task.Run(() => changingResolver.Resolve(["changing"]), Ct);
        try
        {
            await changingCandidates.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            changingCandidates.Set("templates/changing.json", """{"v":1,"blocks":[]}""");
            changingResolver.Invalidate();
        }
        finally
        {
            changingCandidates.Release();
        }

        Assert.Equal("templates/changing.liquid", await oldResolution.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Equal("templates/changing.json", changingResolver.Resolve(["changing"]));

        // —— 步骤：候选具体度优先，随后按来源层、同层 JSON 优先 ——
        var childTemplates = new ControlledTemplateFiles();
        var parentTemplates = new ControlledTemplateFiles();
        childTemplates.Set("templates/single.liquid", "子主题 Liquid");
        parentTemplates.Set("templates/single.json", "父主题 JSON");
        parentTemplates.Set("templates/single-post.json", "父主题具体候选");
        var layeredResolver = new TemplateResolver(new LayeredFileProvider(cacheLookups: true, [childTemplates, parentTemplates]));
        Assert.Equal("templates/single.liquid", layeredResolver.Resolve(["single"]));
        Assert.Equal("templates/single-post.json", layeredResolver.Resolve(["single-post", "single"]));
        childTemplates.Set("templates/single.json", "子主题 JSON");
        layeredResolver.Invalidate();
        Assert.Equal("templates/single.json", layeredResolver.Resolve(["single"]));

        // —— 步骤：模板候选按请求上下文生成 ——
        var context = new RequestContext();
        context.SetMain(new RouteValues { Kind = RouteKind.FrontPage, Path = "/", Types = ["post"] }, ContentPage.Empty);
        Assert.Equal(["front-page", "home", "index"], TemplateResolver.Candidates(context));

        context.SetMain(new RouteValues { Kind = RouteKind.Archive, Path = "/events", Types = ["event"] }, ContentPage.Empty);
        Assert.Equal(["archive-event", "archive", "index"], TemplateResolver.Candidates(context));

        context.SetMain(new RouteValues { Kind = RouteKind.Search, Path = "/search", Types = ["post"], Search = "x" }, ContentPage.Empty);
        Assert.Equal(["search", "index"], TemplateResolver.Candidates(context));

        context.SetMain(RouteValues.NotFound("/x"), ContentPage.Empty);
        Assert.Equal(["404", "index"], TemplateResolver.Candidates(context));

        var content = new Content { Id = 1, Uid = Guid.Empty, Type = "post", Status = ContentStatus.Published, Slug = "hello", Title = "Hello", Locale = "zh-CN", CreatedAt = DateTimeOffset.UnixEpoch, UpdatedAt = DateTimeOffset.UnixEpoch, Version = 0, Template = "full-width" };
        context.SetMain(new RouteValues { Kind = RouteKind.Singular, Path = "/hello", Types = ["post"], Slug = "hello" }, new ContentPage([content], 1, 1, 1));
        Assert.Equal(["full-width", "single-post-hello", "single-post", "single", "singular", "index"], TemplateResolver.Candidates(context));

        var page = content with { Type = "page", Slug = "photo-blog", Template = null };
        context.SetMain(new RouteValues { Kind = RouteKind.Singular, Path = "/photo-blog", Types = ["page"], Slug = page.Slug }, new ContentPage([page], 1, 1, 1));
        Assert.Equal(["single-page-photo-blog", "page-photo-blog", "page-1", "single-page", "page", "single", "singular", "index"],
            TemplateResolver.Candidates(context));

        // —— 步骤：令牌编译成 CSS 自定义属性，子主题覆盖父主题 ——
        using var parent = JsonDocument.Parse("""{ "color": { "palette": [ { "slug": "primary", "value": "#111" }, { "slug": "text", "value": "#222" } ] }, "layout": { "contentSize": "720px" }, "spacing": { "scale": [ "4px", "8px" ] } }""");
        using var child = JsonDocument.Parse("""{ "color": { "palette": [ { "slug": "primary", "value": "#f00;}</style><script>" } ] }, "typography": { "fontSizes": [ { "slug": "xl", "value": "2rem" } ] } }""");

        var css = TokenCss.Compile([parent.RootElement.Clone(), child.RootElement.Clone()]);

        // 分层合并保持 settings 的结构顺序（color → typography → layout → spacing），子主题新加的槽位落在它所属的分组里
        Assert.Equal(":root{--np-color-primary:#f00/stylescript;--np-color-text:#222;--np-font-size-xl:2rem;--np-layout-content:720px;--np-spacing-1:4px;--np-spacing-2:8px;}", css);
        Assert.Null(TokenCss.Compile([null]));
    }

    [Fact]
    public async Task 单页由默认主题的模板渲染并经过标题过滤器()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(HelloHooksPlugin)], cancellationToken: Ct);
        await SeedAsync(site, "测试站");

        // 默认多域名模式下，canonical 跟随当前请求 Host；关闭后固定输出主域名。
        var mirrorResponse = await site.SendAsync(new TestRequest("/hello-world") { Headers = ApiClient.Headers(("Host", "mirror.example.test")) }, Ct);
        Assert.Equal(200, mirrorResponse.StatusCode);
        Assert.Contains("<link rel=\"canonical\" href=\"http://mirror.example.test/hello-world\">", mirrorResponse.Body, StringComparison.Ordinal);
        await using (var scope = site.CreateScope())
        {
            var general = scope.ServiceProvider.GetRequiredService<NetPress.Settings.IGeneralSettings>();
            await general.SaveAsync((await general.GetAsync(Ct)) with { UrlFromRequest = false }, Ct);
            var blocks = scope.ServiceProvider.GetRequiredService<NetPress.Blocks.IBlockRenderer>();
            var titleTree = new BlockTree { Blocks = [new Block { Type = "core/site-title" }] };
            Assert.Contains("href=\"https://example.test/\"", (await blocks.RenderAsync(titleTree, cancellationToken: Ct)).Value, StringComparison.Ordinal);
            await general.SaveAsync((await general.GetAsync(Ct)) with { UrlFromRequest = true }, Ct);
            Assert.Contains("href=\"/\"", (await blocks.RenderAsync(titleTree, cancellationToken: Ct)).Value, StringComparison.Ordinal);
            await general.SaveAsync((await general.GetAsync(Ct)) with { UrlFromRequest = false }, Ct);
        }

        var response = await site.SendAsync("/hello-world", Ct);

        Assert.Equal(200, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<!doctype html>", html, StringComparison.Ordinal);
        Assert.Contains("<html lang=\"zh-CN\">", html, StringComparison.Ordinal);
        Assert.Contains("<title>Hello World ✦ · 测试站</title>", html, StringComparison.Ordinal);
        Assert.Contains("<link rel=\"canonical\" href=\"https://example.test/hello-world\">", html, StringComparison.Ordinal);
        Assert.Contains("<style id=\"np-tokens\" nonce=\"", html, StringComparison.Ordinal);
        Assert.Contains(":root{--np-color-primary:#2f5fd0;", html, StringComparison.Ordinal);
        // 主题的 assets/main.css 走资源注册表（句柄 = 主题 ID，每页排队）
        Assert.Contains("<link rel=\"stylesheet\" id=\"aurora-css\" href=\"/_themes/aurora/0.1.0/main.css\">", html, StringComparison.Ordinal);
        Assert.Contains("<body class=\"singular singular-post\">", html, StringComparison.Ordinal);
        Assert.Contains("<article class=\"entry format-standard\">", html, StringComparison.Ordinal);
        Assert.Contains("<h1>Hello World ✦</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<p>你好，世界 &lt;b&gt;</p>", html, StringComparison.Ordinal);
        Assert.Contains("<p class=\"site-title\"><a href=\"/\">测试站</a></p>", html, StringComparison.Ordinal);
        Assert.Contains("<nav class=\"np-menu np-menu-primary\" aria-label=\"主导航\" data-menu=\"primary\"></nav>", html, StringComparison.Ordinal);
        Assert.Contains("2026年1月1日", html, StringComparison.Ordinal);
        Assert.Contains("<aside class=\"author-box\">", html, StringComparison.Ordinal);

        // 朴素固定链接（/?p=id）的规范地址必须包含查询参数而非退化为站根 /。
        long helloId;
        await using (var scope = site.CreateScope())
        {
            helloId = (await scope.ServiceProvider.GetRequiredService<IContentStore>().FindAsync("post", "hello-world", Ct))!.Id;
            await scope.ServiceProvider.GetRequiredService<NetPress.Settings.ISettingStore>().SaveAsync(
                PermalinkSettings.Key,
                PermalinkSettingsProvider.ToJson(new PermalinkSettings("", null, null)),
                cancellationToken: Ct);
            await scope.ServiceProvider.GetRequiredService<PermalinkSettingsProvider>().RefreshAsync(Ct);
        }
        var plainResponse = await site.SendAsync($"/?p={helloId}", Ct);
        Assert.Equal(200, plainResponse.StatusCode);
        Assert.Contains($"<link rel=\"canonical\" href=\"https://example.test/?p={helloId}\">", plainResponse.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 首页搜索404分页沙箱与核心兜底()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await SeedAsync(site, "测试站");
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            for (var i = 1; i <= 11; i++)
            {
                _ = await store.SaveAsync(new ContentDraft("post") { Title = $"P{i}", Status = ContentStatus.Published }, Ct);
            }
        }

        // —— 步骤：首页、搜索、404 与分页用对应模板 ——
        var front = await site.SendAsync("/", Ct);
        Assert.Equal(200, front.StatusCode);
        Assert.Contains("<body class=\"home\">", front.Body, StringComparison.Ordinal);
        Assert.Contains("<article class=\"card format-standard\">", front.Body, StringComparison.Ordinal);
        Assert.Contains("rel=\"next\" href=\"/page/2\"", front.Body, StringComparison.Ordinal);
        Assert.Contains("<title>测试站</title>", front.Body, StringComparison.Ordinal);

        var second = await site.SendAsync("/page/2", Ct);
        Assert.Contains("<body class=\"home paged\">", second.Body, StringComparison.Ordinal);
        Assert.Contains("rel=\"prev\" href=\"/\"", second.Body, StringComparison.Ordinal);

        var search = await site.SendAsync("/search?q=Hello", Ct);
        Assert.Equal(200, search.StatusCode);
        Assert.Contains("<title>搜索：Hello · 测试站</title>", search.Body, StringComparison.Ordinal);
        Assert.Contains("/hello-world", search.Body, StringComparison.Ordinal);

        var missing = await site.SendAsync("/no-such-page", Ct);
        Assert.Equal(404, missing.StatusCode);
        Assert.Contains("<section class=\"not-found\">", missing.Body, StringComparison.Ordinal);
        Assert.Contains("<body class=\"error404\">", missing.Body, StringComparison.Ordinal);

        // —— 步骤：沙箱只放行视图模型与基元 ——
        var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();

        Assert.Equal("[][][]", runtime.RenderString("[{{ leak }}][{{ leak.connection_string }}][{{ leak.ConnectionString }}]", c => c.SetValue("leak", new Leaky())));
        Assert.Equal("&lt;b&gt;|<b>", runtime.RenderString("{{ s }}|{{ h }}", c =>
        {
            c.SetValue("s", "<b>");
            c.SetValue("h", new Html("<b>"));
        }));
        Assert.Equal("中文", runtime.RenderString("{{ s }}", c => c.SetValue("s", "中文")));
        Assert.Equal("2026年1月5日 08:03", runtime.RenderString("{{ d | date: '%Y年%-m月%-d日 %H:%M' }}", c => c.SetValue("d", new DateTimeOffset(2026, 1, 5, 0, 3, 0, TimeSpan.Zero))));
        Assert.Equal("第一段 第二…", runtime.RenderString("{{ h | excerpt: 6 }}", c => c.SetValue("h", new Html("<p>第一段</p> <p>第二段</p>"))));
        Assert.Equal("/_themes/aurora/0.1.0/main.css|", runtime.RenderString("{{ 'main.css' | asset_url }}|{{ 'nope.css' | asset_url }}"));
        Assert.Throws<InvalidOperationException>(() => runtime.RenderString("{% for i in (1..100000) %}{% for j in (1..100000) %}x{% endfor %}{% endfor %}"));

        // Liquid {% query %} 无论省略类型还是显式指定内部类型（pattern），均只返回公开内容类型
        await using (var queryScope = site.CreateScope())
        {
            var queryStore = queryScope.ServiceProvider.GetRequiredService<IContentStore>();
            Assert.False((await queryStore.SaveAsync(new ContentDraft(NetPress.Blocks.PatternContent.Type)
            {
                Title = "主题内部样板保密",
                Slug = "theme-secret-pattern",
                Status = ContentStatus.Published,
                Body = NetPress.Blocks.BlockTree.FromText("内部样板片段"),
            }, Ct)).Vetoed);
            var queryPage = new PageContext
            {
                Title = "query",
                Canonical = null,
                Assets = new NetPress.Theming.Assets.PageAssets(
                    queryScope.ServiceProvider.GetRequiredService<NetPress.Assets.IAssetRegistry>(),
                    queryScope.ServiceProvider.GetRequiredService<NetPress.Theming.Assets.AssetQueue>()),
                HeadHtml = Html.Empty,
                FooterHtml = Html.Empty,
                Principal = NetPress.Users.NetPressClaims.Anonymous,
                Services = queryScope.ServiceProvider,
                CancellationToken = Ct,
            };
            var allQuery = runtime.RenderString("{% query limit: 50 as items %}{% for x in items %}{{ x.title }}|{% endfor %}", c => c.AmbientValues[PageContext.AmbientKey] = queryPage);
            Assert.Contains("P1|", allQuery, StringComparison.Ordinal);
            Assert.DoesNotContain("主题内部样板保密", allQuery, StringComparison.Ordinal);
            var internalOnlyQuery = runtime.RenderString("{% query type: 'pattern' as parts %}{% for x in parts %}{{ x.title }}|{% endfor %}", c => c.AmbientValues[PageContext.AmbientKey] = queryPage);
            Assert.Equal("", internalOnlyQuery);

            // {% query %} 的 exclude 必须下推数据库，确保返回满页条数且不包含被排除项。
            var firstPost = (await queryStore.QueryAsync(new ContentQuery { Types = ["post"], Statuses = [ContentStatus.Published], PageSize = 1 }, Ct)).Items[0];
            var excludedQuery = runtime.RenderString(
                $"{{% query type: 'post', limit: 3, page: 1, exclude: {firstPost.Id} as paged %}}{{{{ paged.size }}}}|{{% for x in paged %}}{{{{ x.id }}}},{{% endfor %}}",
                c => c.AmbientValues[PageContext.AmbientKey] = queryPage);
            Assert.StartsWith("3|", excludedQuery, StringComparison.Ordinal);
            Assert.DoesNotContain($",{firstPost.Id},", "," + excludedQuery.Split('|')[1], StringComparison.Ordinal);

            // 附件父内容为草稿时，匿名视角下的 AttachmentView 不得泄露父内容 ID、标题与链接。
            var draftParent = (await queryStore.SaveAsync(new ContentDraft("post") { Title = "保密草稿父文", Status = ContentStatus.Draft }, Ct)).Content!;
            var mediaLib = queryScope.ServiceProvider.GetRequiredService<NetPress.Media.IMediaLibrary>();
            var attachedMedia = (await mediaLib.UploadAsync(new NetPress.Media.MediaUpload { FileName = "draft-pic.png", Content = new MemoryStream(ApiClient.Pixel), Title = "草稿插图" }, Ct)).Item!;
            Assert.Equal(draftParent.Id, (await mediaLib.AttachAsync(attachedMedia.Id, draftParent.Id, Ct))!.AttachedTo);
            var reloadedMedia = (await mediaLib.GetAsync(attachedMedia.Id, Ct))!;
            var httpAccessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
            var previousHttp = httpAccessor.HttpContext;
            try
            {
                httpAccessor.HttpContext = new DefaultHttpContext { User = NetPress.Users.NetPressClaims.Anonymous };
                await using var anonScope = site.CreateScope();
                var views = anonScope.ServiceProvider.GetRequiredService<NetPress.Theming.Views.ContentViewFactory>();
                var anonAttachmentView = await views.AttachmentViewOfAsync(reloadedMedia, Ct);
                Assert.Null(anonAttachmentView.ParentId);
                Assert.Null(anonAttachmentView.ParentTitle);
                Assert.Null(anonAttachmentView.ParentUrl);
            }
            finally
            {
                httpAccessor.HttpContext = previousHttp;
            }
        }

        // —— 步骤：换到 starter，主题缺的模板由核心兜底；没有主题时全用核心；未知主题照常构建 ——
        var toStarter = await site.ShellHost.ReloadAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Theme = "starter" }, Ct);
        Assert.True(toStarter.Succeeded, toStarter.Error?.Message);

        var single = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(200, single.StatusCode);
        Assert.Contains("<article class=\"entry entry-post\">", single.Body, StringComparison.Ordinal);
        // starter 主题没有 settings：令牌来自核心默认层，所以任何主题都有完整的 --np-* 集合
        Assert.Contains(":root{--np-color-primary:#2f5fd0;", single.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("/_themes/starter/", single.Body, StringComparison.Ordinal);

        var starterFront = await site.SendAsync("/", Ct);
        Assert.Contains("<header><a href=\"/\">测试站</a>", starterFront.Body, StringComparison.Ordinal);

        var headless = await site.ShellHost.ReloadAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Theme = null }, Ct);
        Assert.True(headless.Succeeded, headless.Error?.Message);
        var core = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(200, core.StatusCode);
        Assert.Contains("<footer class=\"site-footer\"><p class=\"colophon\">测试站</p></footer>", core.Body, StringComparison.Ordinal);

        var unknownTheme = await site.ShellHost.ReloadAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Theme = "nope" }, Ct);
        Assert.True(unknownTheme.Succeeded);
        Assert.Equal(200, (await site.SendAsync("/hello-world", Ct)).StatusCode);
    }

    [Fact]
    public async Task 渲染钩子与模板候选钩子()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RenderHooksPlugin)], cancellationToken: Ct);
        await SeedAsync(site, "测试站");

        var html = (await site.SendAsync("/hello-world", Ct)).Body;

        Assert.Contains("<meta name=\"x-test\" content=\"head\">", html, StringComparison.Ordinal);
        Assert.Contains("<!-- footer -->", html, StringComparison.Ordinal);
        Assert.Contains("<title>Hello World | 测试站</title>", html, StringComparison.Ordinal);
        Assert.Contains("<body class=\"singular singular-post season-autumn\">", html, StringComparison.Ordinal);
        Assert.Contains("<section class=\"not-found\">", (await site.SendAsync("/hello-world?as=404", Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 主题包安装替换并发安全模式与删除事务回滚()
    {
        FaultableDescriptorStore? faultableDescriptors = null;
        FaultablePackageStore? faultablePackages = null;
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(HelloHooksPlugin)],
            configure: kernel => kernel.ConfigurePlugins(o => o.SyncPackages = true),
            theme: "aurora",
            themesPath: SiteFactory.ThemesPath,
            install: true,
            cancellationToken: Ct,
            hostServices: services =>
            {
                services.AddSingleton<ShellDescriptorStore>();
                services.AddSingleton<IShellDescriptorStore>(sp => faultableDescriptors = new FaultableDescriptorStore(sp.GetRequiredService<ShellDescriptorStore>()));
                services.AddSingleton<PluginPackageStore>();
                services.AddSingleton<IPluginPackageStore>(sp => faultablePackages = new FaultablePackageStore(sp.GetRequiredService<PluginPackageStore>()));
            });

        var installer = site.HostServices.GetRequiredService<IThemeInstaller>();
        var themesCatalog = site.HostServices.GetRequiredService<IThemeCatalog>();
        var hostLock = site.HostServices.GetRequiredService<SiteMutationLock>();
        await faultableDescriptors!.SaveAsync(site.Shell.Descriptor, Ct);
        Assert.Same(hostLock, site.HostServices.GetRequiredService<SiteMutationLock>());
        Assert.NotNull(themesCatalog.Find("aurora"));

        // —— 步骤 1：ThemeDataEraser 事务回滚 + cleanup-failed 保留包与数据 → 恢复后 retry 成功；随后验证 package-store 回滚与恢复 ——
        const string txTheme = "tx-theme";
        await using (var pkg = BuildThemePackageStream(txTheme, "1.0.0"))
        {
            var res = await installer.InstallAsync(pkg, cancellationToken: Ct);
            Assert.True(res.Succeeded, string.Join("；", res.Errors.Select(static e => e.Message)));
        }

        var settingsKey = ThemeSettingsStore.KeyOf(txTheme);
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Settings.Add(new SettingRecord { Key = settingsKey, Value = "{}" });
            db.ThemeTemplates.Add(new ThemeTemplateRecord { ThemeId = txTheme, Path = "templates/index.liquid", Content = "custom" });
            db.ThemeRegions.Add(new ThemeRegionRecord { ThemeId = txTheme, Region = "header", Body = "{}" });
            await db.SaveChangesAsync(Ct);
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER tr_fail_theme_region_delete BEFORE DELETE ON theme_regions BEGIN SELECT RAISE(ABORT, 'simulated-region-delete-fail'); END;",
                Ct);
        }

        var cleanupFailed = await installer.DeleteAsync(txTheme, deleteData: true, Ct);
        Assert.False(cleanupFailed.Succeeded);
        Assert.Equal("cleanup-failed", cleanupFailed.Code);
        Assert.Contains(installer.Installed(), p => p.Id == txTheme);
        Assert.Contains(await faultablePackages!.ListAsync(Ct), p => p.Id == txTheme);
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.True(await db.Settings.AnyAsync(s => s.Key == settingsKey, Ct));
            Assert.True(await db.ThemeTemplates.AnyAsync(t => t.ThemeId == txTheme, Ct));
            Assert.True(await db.ThemeRegions.AnyAsync(r => r.ThemeId == txTheme, Ct));
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER tr_fail_theme_region_delete;", Ct);
        }

        faultablePackages.FailRemove = true;
        var storeFailedAfterCleanup = await installer.DeleteAsync(txTheme, deleteData: true, Ct);
        Assert.False(storeFailedAfterCleanup.Succeeded);
        Assert.Equal("package-store", storeFailedAfterCleanup.Code);
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.False(await db.Settings.AnyAsync(s => s.Key == settingsKey, Ct));
            Assert.False(await db.ThemeTemplates.AnyAsync(t => t.ThemeId == txTheme, Ct));
            Assert.False(await db.ThemeRegions.AnyAsync(r => r.ThemeId == txTheme, Ct));
        }

        faultablePackages.FailRemove = false;
        var retryDelete = await installer.DeleteAsync(txTheme, deleteData: false, Ct);
        Assert.True(retryDelete.Succeeded, retryDelete.Message);
        Assert.DoesNotContain(installer.Installed(), p => p.Id == txTheme);
        Assert.DoesNotContain(await faultablePackages.ListAsync(Ct), p => p.Id == txTheme);

        // —— 步骤 2：deleteData=false 共享存储删除失败时必须保留本地包 ——
        const string localRetainedTheme = "retained-local";
        await using (var pkg = BuildThemePackageStream(localRetainedTheme, "1.0.0"))
        {
            Assert.True((await installer.InstallAsync(pkg, cancellationToken: Ct)).Succeeded);
        }

        faultablePackages.FailRemove = true;
        var packageOnlyFail = await installer.DeleteAsync(localRetainedTheme, deleteData: false, Ct);
        Assert.False(packageOnlyFail.Succeeded);
        Assert.Equal("package-store", packageOnlyFail.Code);
        Assert.Contains(installer.Installed(), p => p.Id == localRetainedTheme);
        faultablePackages.FailRemove = false;
        Assert.True((await installer.DeleteAsync(localRetainedTheme, deleteData: false, Ct)).Succeeded);

        // —— 步骤 3：仅存在于共享存储的孤立主题可被删除；descriptors.LoadAsync 失败返回 descriptor-store ——
        const string orphanTheme = "store-orphan";
        await using (var orphanPkg = BuildThemePackageStream(orphanTheme, "1.0.0"))
        {
            await faultablePackages.SaveAsync(new StoredPackageInfo(orphanTheme, "1.0.0", "01", "upload", null, null, DateTimeOffset.UnixEpoch, orphanPkg.Length), orphanPkg, Ct);
        }

        Assert.DoesNotContain(installer.Installed(), p => p.Id == orphanTheme);
        Assert.Contains(await faultablePackages.ListAsync(Ct), p => p.Id == orphanTheme);

        faultableDescriptors!.FailLoad = true;
        var descError = await installer.DeleteAsync(orphanTheme, deleteData: false, Ct);
        Assert.False(descError.Succeeded);
        Assert.Equal("descriptor-store", descError.Code);
        faultableDescriptors.FailLoad = false;

        var orphanDeleted = await installer.DeleteAsync(orphanTheme, deleteData: false, Ct);
        Assert.True(orphanDeleted.Succeeded, orphanDeleted.Message);
        Assert.DoesNotContain(await faultablePackages.ListAsync(Ct), p => p.Id == orphanTheme);

        // —— 步骤 4：Bundled 覆盖包的 deleteData=true 返回 other-versions-installed，deleteData=false 恢复 Bundled ——
        await using (var auroraOverride = BuildThemePackageStream("aurora", "9.0.0"))
        {
            Assert.True((await installer.InstallAsync(auroraOverride, new ThemeInstallOptions { Replace = true }, Ct)).Succeeded);
        }

        await using (var scope = site.CreateScope())
        {
            var switched = await scope.ServiceProvider.GetRequiredService<ShellChanges>().ActivateThemeAsync("starter", Ct);
            Assert.True(switched.Succeeded, switched.Message);
        }

        var themeDirectory = site.HostServices.GetRequiredService<ThemeDirectory>();
        Assert.Equal(ThemeOrigin.Installed, themeDirectory.Find("aurora")?.Origin);
        var bundledGuard = await installer.DeleteAsync("aurora", deleteData: true, Ct);
        Assert.False(bundledGuard.Succeeded);
        Assert.Equal("other-versions-installed", bundledGuard.Code);
        var overrideRemoved = await installer.DeleteAsync("aurora", deleteData: false, Ct);
        Assert.True(overrideRemoved.Succeeded, overrideRemoved.Message);
        Assert.Equal(ThemeOrigin.Bundled, themeDirectory.Find("aurora")?.Origin);

        // —— 步骤 5：ReplaceAsync 并发单胜者与目标身份变化拦截（replace-changed） ——
        const string repTheme = "rep-theme";
        await using (var pkg10 = BuildThemePackageStream(repTheme, "1.0.0"))
        {
            Assert.True((await installer.InstallAsync(pkg10, cancellationToken: Ct)).Succeeded);
        }

        ThemeInstallResult? pending1;
        await using (var pkg20 = BuildThemePackageStream(repTheme, "2.0.0"))
        {
            pending1 = await installer.InstallAsync(pkg20, cancellationToken: Ct);
        }

        Assert.Equal(ThemeInstallOutcome.Exists, pending1.Outcome);
        Assert.NotNull(pending1.PendingId);
        var raceResults = await Task.WhenAll(
            Task.Run(() => installer.ReplaceAsync(pending1.PendingId!, Ct), Ct),
            Task.Run(() => installer.ReplaceAsync(pending1.PendingId!, Ct), Ct));
        Assert.Single(raceResults, static r => r.Succeeded);
        Assert.Single(raceResults, static r => !r.Succeeded && r.Errors.Any(static e => e.Code == "pending-expired"));

        ThemeInstallResult? pending2;
        await using (var pkg30 = BuildThemePackageStream(repTheme, "3.0.0"))
        {
            pending2 = await installer.InstallAsync(pkg30, cancellationToken: Ct);
        }

        Assert.NotNull(pending2.PendingId);
        await using (var pkg21 = BuildThemePackageStream(repTheme, "2.1.0"))
        {
            Assert.True((await installer.InstallAsync(pkg21, new ThemeInstallOptions { Replace = true }, Ct)).Succeeded);
        }

        var replaceChanged = await installer.ReplaceAsync(pending2.PendingId!, Ct);
        Assert.False(replaceChanged.Succeeded);
        Assert.Contains(replaceChanged.Errors, static e => e.Code == "replace-changed");
        Assert.True((await installer.DeleteAsync(repTheme, deleteData: false, Ct)).Succeeded);

        // —— 步骤 6：SafeMode 下更新活跃主题必须保留持久化目标描述里的插件（不被 SafeMode 精简列表覆盖） ——
        const string safeTheme = "safe-theme";
        await using (var safe10 = BuildThemePackageStream(safeTheme, "1.0.0"))
        {
            Assert.True((await installer.InstallAsync(safe10, cancellationToken: Ct)).Succeeded);
        }

        await using (var scope = site.CreateScope())
        {
            var activated = await scope.ServiceProvider.GetRequiredService<ShellChanges>().ActivateThemeAsync(safeTheme, Ct);
            Assert.True(activated.Succeeded, activated.Message);
        }

        var persistedBefore = await faultableDescriptors.LoadAsync(Ct);
        Assert.NotNull(persistedBefore);
        var helloId = site.Shell.Plugins.Single(static p => p.Instance is HelloHooksPlugin).Context.Id;
        Assert.Contains(persistedBefore.Plugins, p => p.Id == helloId);

        // 仅在内存 ShellHost 切入 SafeMode，不覆盖持久化描述，再安装 safe-theme 1.1.0
        await site.ShellHost.BootAsync(
            persistedBefore with
            {
                Version = persistedBefore.Version + 1,
                Plugins = [new PluginRef("acme.missing-trigger-safemode", SemanticVersion.Parse("1.0.0"))],
            },
            Ct);
        Assert.True(site.Shell.IsSafeMode);

        await using (var safe11 = BuildThemePackageStream(safeTheme, "1.1.0"))
        {
            var safeUpgrade = await installer.InstallAsync(safe11, new ThemeInstallOptions { Replace = true }, Ct);
            Assert.True(safeUpgrade.Succeeded, string.Join("；", safeUpgrade.Errors.Select(static e => e.Message)));
        }

        var persistedAfter = await faultableDescriptors.LoadAsync(Ct);
        Assert.NotNull(persistedAfter);
        Assert.Equal(persistedBefore.Version + 1, persistedAfter.Version);
        Assert.Contains(persistedAfter.Plugins, p => p.Id == helloId);
        Assert.Equal("1.1.0", installer.Installed().Single(p => p.Id == safeTheme).Version);
    }

    private static MemoryStream BuildThemePackageStream(string id, string version, string? parent = null)
    {
        var buffer = new MemoryStream();
        var parentJson = parent is null ? "" : $$""", "parent": "{{parent}}" """;
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write("theme.json", $$"""{"id":"{{id}}","name":"{{id}}","version":"{{version}}"{{parentJson}}}""");
            Write("templates/index.liquid", "<p>{{id}}</p>");

            void Write(string path, string content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(content);
            }
        }

        buffer.Position = 0;
        return buffer;
    }

    private static async Task SeedAsync(TestSite site, string siteName)
    {
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync(siteName, "https://example.test/", "zh-CN", "Asia/Shanghai", cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        _ = await store.SaveAsync(new ContentDraft("post") { Title = "Hello World", Status = ContentStatus.Published, Body = BlockTree.FromText("你好，世界 <b>"), Excerpt = "第一篇" }, Ct);
    }

    /// <summary>内存模板提供者：首次指定路径查找捕获快照后等待显式释放。</summary>
    private sealed class ControlledTemplateFiles(string? blockedPath = null) : IFileProvider
    {
        private readonly ConcurrentDictionary<string, IFileInfo> _files = new(StringComparer.Ordinal);
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _blocked;

        public Task Entered => _entered.Task;

        public void Set(string path, string content) => _files[path] = new MemoryTemplateFile(path, content);

        public void Release() => _released.TrySetResult();

        public IFileInfo GetFileInfo(string subpath)
        {
            var snapshot = _files.TryGetValue(subpath, out var file) ? file : new NotFoundFileInfo(subpath);
            if (subpath == blockedPath && Interlocked.Exchange(ref _blocked, 1) == 0)
            {
                _entered.TrySetResult();
                _released.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            }

            return snapshot;
        }

        public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

        public IChangeToken Watch(string filter) => NullChangeToken.Singleton;
    }

    /// <summary>内容不可变的模板文件快照。</summary>
    private sealed class MemoryTemplateFile(string path, string content) : IFileInfo
    {
        private readonly byte[] _bytes = Encoding.UTF8.GetBytes(content);

        public bool Exists => true;

        public long Length => _bytes.Length;

        public string? PhysicalPath => null;

        public string Name => Path.GetFileName(path);

        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;

        public bool IsDirectory => false;

        public Stream CreateReadStream() => new MemoryStream(_bytes, writable: false);
    }

    private sealed class Leaky
    {
        public string ConnectionString { get; } = "Host=db;Password=SECRET";

        public override string ToString() => ConnectionString;
    }

    private sealed class FaultableDescriptorStore(IShellDescriptorStore inner) : IShellDescriptorStore
    {
        public bool FailLoad { get; set; }

        public Task<ShellDescriptor?> LoadAsync(CancellationToken cancellationToken = default) =>
            FailLoad ? throw new IOException("模拟描述读取失败") : inner.LoadAsync(cancellationToken);

        public Task<long?> GetVersionAsync(CancellationToken cancellationToken = default) =>
            FailLoad ? throw new IOException("模拟描述版本读取失败") : inner.GetVersionAsync(cancellationToken);

        public Task SaveAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default) =>
            inner.SaveAsync(descriptor, cancellationToken);
    }

    private sealed class FaultablePackageStore(PluginPackageStore inner) : IPluginPackageStore, IPluginPackageSyncHistory, IThemePackageSyncHistory
    {
        public bool FailRemove { get; set; }

        public Task<IReadOnlyList<StoredPackageInfo>> ListAsync(CancellationToken cancellationToken = default) =>
            inner.ListAsync(cancellationToken);

        public Task<Stream?> OpenAsync(string pluginId, string version, CancellationToken cancellationToken = default) =>
            inner.OpenAsync(pluginId, version, cancellationToken);

        public Task SaveAsync(StoredPackageInfo info, Stream content, CancellationToken cancellationToken = default) =>
            inner.SaveAsync(info, content, cancellationToken);

        public Task<bool> RemoveAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default) =>
            FailRemove ? throw new IOException("模拟共享存储移除失败") : inner.RemoveAsync(pluginId, version, cancellationToken);

        Task<Guid?> IPluginPackageSyncHistory.ObservePluginAsync(string pluginId, string version, string sha256, CancellationToken cancellationToken) =>
            ((IPluginPackageSyncHistory)inner).ObservePluginAsync(pluginId, version, sha256, cancellationToken);

        Task<bool> IPluginPackageSyncHistory.WasPluginRemovedAsync(string pluginId, string version, Guid generation, CancellationToken cancellationToken) =>
            ((IPluginPackageSyncHistory)inner).WasPluginRemovedAsync(pluginId, version, generation, cancellationToken);

        public Task<string?> GetPluginGenerationTokenAsync(CancellationToken cancellationToken = default) =>
            inner.GetPluginGenerationTokenAsync(cancellationToken);

        Task<Guid?> IThemePackageSyncHistory.ObserveAsync(string themeId, string sha256, CancellationToken cancellationToken) =>
            ((IThemePackageSyncHistory)inner).ObserveAsync(themeId, sha256, cancellationToken);

        Task<bool> IThemePackageSyncHistory.WasRemovedAsync(string themeId, Guid generation, CancellationToken cancellationToken) =>
            ((IThemePackageSyncHistory)inner).WasRemovedAsync(themeId, generation, cancellationToken);

        public Task<string?> GetThemeGenerationTokenAsync(CancellationToken cancellationToken = default) =>
            inner.GetThemeGenerationTokenAsync(cancellationToken);
    }
}

/// <summary>渲染钩子与模板候选钩子的测试插件。</summary>
public sealed class RenderHooksPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.FilterAsync(RenderHooks.Head, static (html, _, _) => ValueTask.FromResult(new Html(html.Value + "<meta name=\"x-test\" content=\"head\">\n")), id: "head");
        shell.Hooks.FilterAsync(RenderHooks.Footer, static (html, _, _) => ValueTask.FromResult(new Html(html.Value + "<!-- footer -->")), id: "footer");
        shell.Hooks.Filter(RenderHooks.Title, static (title, _) => title.Replace(" · ", " | ", StringComparison.Ordinal), id: "title");
        shell.Hooks.Filter(RenderHooks.BodyClass, static (classes, _) => classes + " season-autumn", id: "season");
        shell.Hooks.Filter(TemplateHooks.Candidates, static (candidates, request) => request.Route.Path == "/hello-world" && candidates.Contains("single") ? ["404", .. candidates] : candidates, id: "candidates");
        shell.Hooks.Filter(RequestHooks.Routing, static (route, http) => http.Request.Query.ContainsKey("as") ? route with { Path = route.Path } : route, id: "noop");
    }
}
