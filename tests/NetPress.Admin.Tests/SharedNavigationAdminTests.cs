using System.Globalization;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>共享导航管理页只向站点外观管理员开放，且真正接入已有的区块编辑器宿主。</summary>
public sealed class SharedNavigationAdminTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 管理入口权限对话框与内部导航区块编辑宿主保持共享引用()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        await using var scope = site.Site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var menu = (await store.SaveAsync(new ContentDraft(NavigationContent.Type)
        {
            Title = "Shared <导航> & title",
            Status = ContentStatus.Published,
            Body = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/navigation-link","attrs":{"label":"Shared Link","url":"/shared","kind":"custom"}}]}"""),
        }, Ct)).Content!;
        var draft = (await store.SaveAsync(new ContentDraft(NavigationContent.Type) { Title = "Draft menu" }, Ct)).Content!;
        var reference = new BlockTree { Blocks = [new Block { Type = "core/navigation", Attrs = JsonSerializer.SerializeToElement(new { @ref = menu.Id }) }] };
        var second = (await store.SaveAsync(new ContentDraft("post") { Title = "Second post", Body = reference, Status = ContentStatus.Published }, Ct)).Content!;
        const string manager = "/admin/site-editor/navigation";
        var detail = manager + "/" + menu.Id.ToString(CultureInfo.InvariantCulture);
        var editor = "/admin/content/navigation/" + menu.Id.ToString(CultureInfo.InvariantCulture) + "?editor=block";
        foreach (var denied in new[] { site.Editor, site.Author, site.Subscriber })
        {
            Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(manager, denied, Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(detail, denied, Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(editor, denied, Ct)).StatusCode);
        }
        var list = await site.GetAsync(manager, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, list.StatusCode);
        using var listDocument = new HtmlParser().ParseDocument(list.Body);
        Assert.Equal(2, listDocument.QuerySelectorAll("[data-nav-record]").Length);
        Assert.NotNull(listDocument.QuerySelector("[data-nav-home-preview] iframe[src='/']"));
        Assert.Contains("Draft menu", list.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<导航>", list.Body, StringComparison.Ordinal);
        var opened = await site.GetAsync(detail, site.Admin, Ct);
        using var page = new HtmlParser().ParseDocument(opened.Body);
        Assert.Equal(StatusCodes.Status200OK, opened.StatusCode);
        Assert.Equal(menu.Title, page.QuerySelector("h1")!.TextContent);
        Assert.Null(page.QuerySelector(".pg-navigation-manager__site-preview"));
        Assert.NotNull(page.QuerySelector("a[data-nav-item='0'][href='" + editor + "&navigationItem=0']"));
        Assert.NotNull(page.QuerySelector("a[data-nav-add][href='" + editor + "&addNavigationLink=1']"));
        Assert.NotNull(page.QuerySelector("a[href='" + editor + "']"));
        Assert.NotNull(page.QuerySelector("dialog[data-nav-dialog=rename] input[name=title][required]"));
        Assert.NotNull(page.QuerySelector("dialog[data-nav-dialog=delete] button[data-nav-cancel][autofocus]"));
        Assert.NotNull(page.QuerySelector("[data-nav-action=duplicate]"));
        Assert.NotNull(page.QuerySelector("[data-np-mount=module][data-np-module='/_content/NetPress.Admin/navigation-manager.js'] script[data-np-ctx]"));
        Assert.Contains("Shared Link", opened.Body, StringComparison.Ordinal);
        var boot = await site.GetAsync(editor, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, boot.StatusCode);
        using var bootDocument = new HtmlParser().ParseDocument(boot.Body);
        Assert.NotNull(bootDocument.QuerySelector("[data-np-content-type=navigation]"));
        using var data = JsonDocument.Parse(bootDocument.QuerySelector("#np-editor-data")!.TextContent);
        Assert.Equal(manager, data.RootElement.GetProperty("urls").GetProperty("list").GetString());
        Assert.Equal(menu.Id, data.RootElement.GetProperty("contentId").GetInt64());
        Assert.Contains("/admin/content/navigation/", data.RootElement.GetProperty("urls").GetProperty("edit").GetString(), StringComparison.Ordinal);
        var revisions = await site.GetAsync("/admin/content/navigation/" + menu.Id.ToString(CultureInfo.InvariantCulture) + "/revisions", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, revisions.StatusCode);
        var classic = await site.GetAsync("/admin/menus", site.Admin, Ct);
        Assert.Contains("href=\"/admin/site-editor/navigation\"", classic.Body, StringComparison.Ordinal);
        // 重命名、复制与删除管理对象均不能改写文章中的稳定引用。
        await store.SaveAsync(menu.ToDraft() with { Title = "Renamed Shared" }, Ct);
        var renamed = await site.GetAsync(detail, site.Admin, Ct);
        Assert.Contains("Renamed Shared", renamed.Body, StringComparison.Ordinal);
        Assert.Equal(menu.Id, (await store.GetAsync(second.Id, Ct))!.Body.Blocks[0].Attrs!.Value.GetProperty("ref").GetInt64());
        await store.DeleteAsync(menu.Id, Ct);
        var unavailable = await site.GetAsync(detail, site.Admin, Ct);
        Assert.Contains("role=\"status\"", unavailable.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-nav-record data-id=\"" + menu.Id.ToString(CultureInfo.InvariantCulture) + "\"", unavailable.Body, StringComparison.Ordinal);
        Assert.Equal(menu.Id, (await store.GetAsync(second.Id, Ct))!.Body.Blocks[0].Attrs!.Value.GetProperty("ref").GetInt64());
        Assert.NotNull(await store.GetAsync(draft.Id, Ct));
        var lastMenu = await site.GetAsync(manager, site.Admin, Ct);
        using var lastMenuDocument = new HtmlParser().ParseDocument(lastMenu.Body);
        Assert.Equal(draft.Title, lastMenuDocument.QuerySelector("h1")!.TextContent);
        Assert.NotNull(lastMenuDocument.QuerySelector("[data-nav-home-preview] iframe[src='/']"));
        Assert.Equal(draft.Id.ToString(CultureInfo.InvariantCulture),
            lastMenuDocument.QuerySelector("[data-np-navigation-workspace]")?.GetAttribute("data-np-content-id"));
        Assert.Null(lastMenuDocument.QuerySelector("[data-nav-fallback]"));
    }
}
