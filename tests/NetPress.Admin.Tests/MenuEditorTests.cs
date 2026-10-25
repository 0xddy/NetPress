using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Endpoints;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Menus;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Admin.Tests;

/// <summary>菜单页（35 P09，照 WordPress nav-menus.php）：菜单的新建 / 改名 / 删除、三种添加项、「保存菜单」带上整棵结构、
/// 照 nav-menu.js 的五种挪动与移除、「添加至菜单」的脚本请求、位置分配、能力与防伪。</summary>
public sealed partial class MenuEditorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 一个菜单都没有时直接给新建表单()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync(AdminPaths.Menus, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">菜单</h1>", html, StringComparison.Ordinal);
        // 照 WordPress：右栏直接是「菜单名称 + 创建菜单」，左栏「添加菜单项」变灰（inert）
        Assert.Contains("在此创建您的第一个菜单。", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-menu-new-name\"", html, StringComparison.Ordinal);
        Assert.Contains("value=\"create\"", html, StringComparison.Ordinal);
        Assert.Contains(">创建菜单</button>", html, StringComparison.Ordinal);
        Assert.Contains("pg-menus__side is-disabled", html, StringComparison.Ordinal);
        // 没有菜单可回，所以没有「取消」
        Assert.DoesNotContain(">取消</a>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 新建菜单后加内容项术语项与自定义链接()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        long post;
        long category;
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            post = (await contents.SaveAsync(new ContentDraft("post") { Title = "武功山露营", Status = ContentStatus.Published }, Ct)).Content!.Id;
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            category = (await terms.SaveAsync(new TermDraft("category") { Name = "装备", Slug = "gear" }, Ct)).Term!.Id;
        }

        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var created = await site.FormAsync(
            MenuActionEndpoints.MenuPath,
            Fields(("action", "create"), ("name", "主导航"), ("returnUrl", AdminPaths.Menus), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, created.StatusCode);
        Assert.Equal(("success", "已新建。"), Flash(created));
        var menuId = await OnlyMenuAsync(site);
        Assert.StartsWith(AdminPaths.Menus + "?menu=" + Str(menuId), created.Headers.Location.ToString(), StringComparison.Ordinal);

        // 页面上三个「添加项」面板：内容（类型下拉 + 搜索）、术语（分类法 + 搜索）、自定义链接
        var page = await site.GetAsync(AdminPaths.Menus + "?menu=" + Str(menuId), site.Admin, Ct);
        Assert.Contains("id=\"np-menu-type\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-menu-qc\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-menu-taxonomy\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-menu-qt\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"add-content\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"add-term\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"add-url\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("武功山露营", page.Body, StringComparison.Ordinal);
        Assert.Contains("从左边栏中添加菜单项目。", page.Body, StringComparison.Ordinal);
        Assert.Contains("在下面编辑您的菜单，或<a href=\"/admin/menus?menu=" + Str(menuId) + "&amp;new=1\">创建一个新菜单</a>。", page.Body, StringComparison.Ordinal);

        // 内容项（没有标签，显示时用标题）
        await AddAsync(site, token, cookie, menuId, 1, ("action", "add-content"), ("target", Str(post)));
        // 术语项
        await AddAsync(site, token, cookie, menuId, 2, ("action", "add-term"), ("target", Str(category)));
        // 自定义链接；不填地址的是分组标题
        await AddAsync(site, token, cookie, menuId, 3, ("action", "add-url"), ("label", "投稿"), ("url", "https://forms.example.com/"));
        await AddAsync(site, token, cookie, menuId, 4, ("action", "add-url"), ("label", "路线"));

        var menu = await ReadAsync(site, menuId);
        Assert.Equal($"content#{post} / term#{category} / 投稿 / 路线", Outline(menu));
        Assert.Equal([MenuItemKinds.Content, MenuItemKinds.Term, MenuItemKinds.Url, MenuItemKinds.Custom], menu.Items.OrderBy(static i => i.SortOrder).Select(static i => i.Kind));
        Assert.Equal("https://forms.example.com/", menu.Items.Single(static i => i.Kind == MenuItemKinds.Url).Url);

        // 树里显示解析出来的标签、目标与种类徽标
        var tree = await site.GetAsync(AdminPaths.Menus + "?menu=" + Str(menuId), site.Admin, Ct);
        Assert.Contains("id=\"np-menu-to-edit\"", tree.Body, StringComparison.Ordinal);
        Assert.Contains("<span class=\"pg-menus__label\" data-np-menu-title>武功山露营</span>", tree.Body, StringComparison.Ordinal);
        Assert.Contains("<span class=\"pg-menus__label\" data-np-menu-title>装备</span>", tree.Body, StringComparison.Ordinal);
        // 扁平的一串，深度用类名；每项的键与深度是「保存菜单」表单的字段
        Assert.Contains("class=\"pg-menus__item pg-menus__item--d0\"", tree.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"order\"", tree.Body, StringComparison.Ordinal);
        Assert.Contains("将各个项目拖到您喜欢的顺序。点击项目右边的箭头可显示其他配置选项。", tree.Body, StringComparison.Ordinal);
        Assert.Contains("分组标题", tree.Body, StringComparison.Ordinal);
        // 「移动至」在每项的设置区里；没展开的都带 hidden（有脚本时就地 slideDown，同 WordPress nav-menu.js）
        Assert.Matches("<div class=\"pg-menus__settings\" id=\"np-menu-settings-[0-9]+\" hidden", tree.Body);
        Assert.DoesNotMatch("<div class=\"pg-menus__settings\" id=\"np-menu-settings-[0-9]+\">", tree.Body);
        var first = menu.Items.OrderBy(static i => i.SortOrder).First().Id;
        var open = await site.GetAsync(AdminPaths.Menus + "?menu=" + Str(menuId) + "&item=" + Str(first), site.Admin, Ct);
        Assert.Contains("<div class=\"pg-menus__settings\" id=\"np-menu-settings-" + Str(first) + "\">", open.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"down:" + Str(first) + "\"", open.Body, StringComparison.Ordinal);
        Assert.Contains(">移动至</span>", open.Body, StringComparison.Ordinal);

        // 一个都没勾：不改菜单，给一句原因
        var nothing = await site.FormAsync(
            MenuActionEndpoints.MenuPath,
            Fields(("action", "add-content"), ("menu", Str(menuId)), ("version", Str(menu.Version)), ("returnUrl", AdminPaths.Menus), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Contains("error=", nothing.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Equal(4, (await ReadAsync(site, menuId)).Items.Count);
    }

    [Fact]
    public async Task 没有脚本时移动至照WordPress的规则挪()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var menuId = await SeedAsync(site, "主导航", "首页", "装备", "路线");
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var items = (await ReadAsync(site, menuId)).Items.OrderBy(static i => i.SortOrder).ToList();
        var home = Str(items[0].Id);
        var gear = Str(items[1].Id);
        var route = Str(items[2].Id);

        // 「下一位」：首页挪到装备后面
        await MoveAsync(site, token, cookie, menuId, "down:" + home);
        Assert.Equal("装备 / 首页 / 路线", Outline(await ReadAsync(site, menuId)));

        // 「装备 下」：首页成为前一个同级项的子项，位置不动
        await MoveAsync(site, token, cookie, menuId, "right:" + home);
        Assert.Equal("装备 / -首页 / 路线", Outline(await ReadAsync(site, menuId)));

        // 「装备 下」：路线也成为装备的子项，排在首页后面
        await MoveAsync(site, token, cookie, menuId, "right:" + route);
        Assert.Equal("装备 / -首页 / -路线", Outline(await ReadAsync(site, menuId)));

        // 「上一位」：前一项是子项，跟它同一层
        await MoveAsync(site, token, cookie, menuId, "up:" + route);
        Assert.Equal("装备 / -路线 / -首页", Outline(await ReadAsync(site, menuId)));

        // 「装备 之外」：升一级、位置不动——后面的首页随之成为路线的子项（扁平表的规则，同 nav-menu.js）
        await MoveAsync(site, token, cookie, menuId, "left:" + route);
        Assert.Equal("装备 / 路线 / -首页", Outline(await ReadAsync(site, menuId)));

        // 「最顶」：连同子项挪到最前面
        await MoveAsync(site, token, cookie, menuId, "top:" + route);
        Assert.Equal("路线 / -首页 / 装备", Outline(await ReadAsync(site, menuId)));

        // 挪不动的给一句原因，菜单不变
        foreach (var move in new[] { "up:" + route, "left:" + route, "right:" + route, "down:" + gear })
        {
            var refused = await SaveStructureAsync(site, token, cookie, menuId, move: move);
            Assert.Contains("error=", refused.Headers.Location.ToString(), StringComparison.Ordinal);
        }

        Assert.Equal("路线 / -首页 / 装备", Outline(await ReadAsync(site, menuId)));

        // 「移动至」只露出能用的挪法（同 nav-menu.js）：第一项没有「上一位」，有「下一位」；首页是路线的子项，有「路线 之外」
        var page = await site.GetAsync(AdminPaths.Menus + "?menu=" + Str(menuId) + "&item=" + route, site.Admin, Ct);
        Assert.Matches("<button[^>]*value=\"up:" + route + "\"[^>]*hidden", page.Body);
        Assert.DoesNotMatch("<button[^>]*value=\"down:" + route + "\"[^>]*hidden", page.Body);
        Assert.Contains(">路线 之外</button>", page.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 保存菜单带上整棵结构标签与新加的项()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        long post;
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            post = (await contents.SaveAsync(new ContentDraft("post") { Title = "武功山露营", Status = ContentStatus.Published }, Ct)).Content!.Id;
        }

        var menuId = await SeedAsync(site, "主导航", "首页", "装备", "路线");
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var items = (await ReadAsync(site, menuId)).Items.OrderBy(static i => i.SortOrder).ToList();
        var home = Str(items[0].Id);
        var gear = Str(items[1].Id);
        var route = Str(items[2].Id);

        // 拖动、挪动、改名、移除、添加之后的样子：路线到最前，首页改名改地址并成为路线的子项，装备删掉，末尾加一个内容项与一个分组标题
        var response = await SaveStructureAsync(
            site,
            token,
            cookie,
            menuId,
            structure: [(route, 0, null), (home, 1, null), ("n1", 0, ("content", Str(post))), ("n2", 1, ("url", null))],
            extra: [("label." + home, "回首页"), ("url." + home, "/start"), ("label.n2", "更多")]);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(("success", "主导航 已更新。"), Flash(response));
        var menu = await ReadAsync(site, menuId);
        Assert.Equal($"路线 / -回首页 / content#{post} / -更多", Outline(menu));
        Assert.Equal("/start", menu.Items.Single(i => i.Id == items[0].Id).Url);
        Assert.DoesNotContain(menu.Items, i => Str(i.Id) == gear);
        Assert.Equal(MenuItemKinds.Custom, menu.Items.Single(static i => i.Label == "更多").Kind);

        // 没有脚本时「移除」：子项升一级留在原处
        var removed = await SaveStructureAsync(site, token, cookie, menuId, remove: route);
        Assert.Equal(StatusCodes.Status302Found, removed.StatusCode);
        Assert.Equal($"回首页 / content#{post} / -更多", Outline(await ReadAsync(site, menuId)));
    }

    [Fact]
    public async Task 添加至菜单的脚本请求返回新行的HTML()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        long post;
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            post = (await contents.SaveAsync(new ContentDraft("post") { Title = "武功山露营", Status = ContentStatus.Published }, Ct)).Content!.Id;
        }

        var menuId = await SeedAsync(site, "主导航", "首页");
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var response = await site.FormAsync(
            MenuActionEndpoints.ItemsPath,
            Fields(("kind", "content"), ("target", Str(post)), ("start", "3"), ("menu", Str(menuId)), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Contains("data-np-menu-item=\"n3\"", response.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"kind.n3\" value=\"content\"", response.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"target.n3\" value=\"" + Str(post) + "\"", response.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-menu-title>武功山露营</span>", response.Body, StringComparison.Ordinal);
        Assert.Contains("is-pending", response.Body, StringComparison.Ordinal);

        // 菜单还没变：保存菜单时才存（同 WordPress 的草稿项）
        Assert.Single((await ReadAsync(site, menuId)).Items);

        // 自定义链接：标签必填
        var bad = await site.FormAsync(MenuActionEndpoints.ItemsPath, Fields(("kind", "url"), ("url", "https://x.example/"), ("__RequestVerificationToken", token)), site.Admin, Cookie(cookie), Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, bad.StatusCode);
        var url = await site.FormAsync(MenuActionEndpoints.ItemsPath, Fields(("kind", "url"), ("url", "https://x.example/"), ("label", "投稿"), ("__RequestVerificationToken", token)), site.Admin, Cookie(cookie), Ct);
        Assert.Contains("name=\"url.n1\" value=\"https://x.example/\"", url.Body, StringComparison.Ordinal);

        // 防伪令牌不对、没有能力都不给
        var forged = await site.FormAsync(MenuActionEndpoints.ItemsPath, Fields(("kind", "url"), ("label", "x")), site.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, forged.StatusCode);
        var (editorToken, editorCookie) = await CsrfAsync(site, site.Editor, "/admin");
        var denied = await site.FormAsync(MenuActionEndpoints.ItemsPath, Fields(("kind", "url"), ("label", "x"), ("__RequestVerificationToken", editorToken)), site.Editor, Cookie(editorCookie), Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task 挂到位置会替换原来挂着的菜单()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var footer = await SeedAsync(site, "页脚菜单", "关于");
        var primary = await SeedAsync(site, "主导航", "首页");
        await using (var scope = site.Site.CreateScope())
        {
            var menus = scope.ServiceProvider.GetRequiredService<IMenuStore>();
            var menu = (await menus.GetAsync(footer, Ct))!;
            var saved = await menus.SaveAsync(menu.ToDraft() with { Locations = ["primary"] }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        // 位置列表里标出「现在挂着谁，保存后替换」
        var page = await site.GetAsync(AdminPaths.Menus + "?menu=" + Str(primary), site.Admin, Ct);
        Assert.Contains("name=\"location\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"primary\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("（当前设置为：页脚菜单）", page.Body, StringComparison.Ordinal);

        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var response = await site.FormAsync(
            MenuActionEndpoints.MenuPath,
            Fields(
                ("action", "save"),
                ("menu", Str(primary)),
                ("version", Str((await ReadAsync(site, primary)).Version)),
                ("name", "顶部导航"),
                ("location", "primary"),
                ("returnUrl", AdminPaths.Menus + "?menu=" + Str(primary)),
                ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(("success", "顶部导航 已更新。"), Flash(response));
        Assert.Equal("顶部导航", (await ReadAsync(site, primary)).Name);
        Assert.Equal(["primary"], (await ReadAsync(site, primary)).Locations);
        Assert.Empty((await ReadAsync(site, footer)).Locations);

        // 名称不能为空
        var empty = await site.FormAsync(
            MenuActionEndpoints.MenuPath,
            Fields(("action", "save"), ("menu", Str(primary)), ("name", " "), ("returnUrl", AdminPaths.Menus), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        var emptyPage = await site.GetAsync(empty.Headers.Location.ToString(), site.Admin, Ct);
        Assert.Contains("np-errsum", emptyPage.Body, StringComparison.Ordinal);
        Assert.Contains("菜单名称不能为空。", emptyPage.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 版本号过时时让用户重新打开()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var menuId = await SeedAsync(site, "主导航", "首页");
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var stale = await site.FormAsync(
            MenuActionEndpoints.MenuPath,
            Fields(
                ("action", "save"),
                ("menu", Str(menuId)),
                ("version", "1"),
                ("name", "改名"),
                ("returnUrl", AdminPaths.Menus + "?menu=" + Str(menuId)),
                ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, stale.StatusCode);
        var page = await site.GetAsync(stale.Headers.Location.ToString(), site.Admin, Ct);
        Assert.Contains("菜单刚被人改过，重新打开再试。", page.Body, StringComparison.Ordinal);
        Assert.Equal("主导航", (await ReadAsync(site, menuId)).Name);
    }

    [Fact]
    public async Task 删除菜单后回到菜单页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var menuId = await SeedAsync(site, "旧版顶部菜单", "首页");
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var response = await site.FormAsync(
            MenuActionEndpoints.MenuPath,
            Fields(("action", "delete"), ("menu", Str(menuId)), ("returnUrl", AdminPaths.Menus + "?menu=" + Str(menuId)), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(AdminPaths.Menus, response.Headers.Location.ToString());
        Assert.Equal(("success", "已删除。"), Flash(response));

        var page = await site.GetAsync(AdminPaths.Menus, site.Admin, Ct);
        Assert.DoesNotContain("旧版顶部菜单", page.Body, StringComparison.Ordinal);
        Assert.Contains("在此创建您的第一个菜单。", page.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有能力的人打不开也改不动()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var menuId = await SeedAsync(site, "主导航", "首页");

        // 编辑没有 site:settings：整页 403，看不到菜单项
        var page = await site.GetAsync(AdminPaths.Menus, site.Editor, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, page.StatusCode);
        Assert.Contains("没有权限打开这一页", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("pg-menus__tree", page.Body, StringComparison.Ordinal);

        // 动作端点自己判能力
        var (token, cookie) = await CsrfAsync(site, site.Editor, "/admin");
        var posted = await site.FormAsync(
            MenuActionEndpoints.MenuPath,
            Fields(("action", "delete"), ("menu", Str(menuId)), ("returnUrl", AdminPaths.Menus), ("__RequestVerificationToken", token)),
            site.Editor,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, posted.StatusCode);
        Assert.Equal(("error", "没有权限管理菜单。"), Flash(posted));
        Assert.NotNull(await ReadAsync(site, menuId));

        // 匿名：401
        var anonymous = await site.FormAsync(MenuActionEndpoints.MenuPath, Fields(("action", "delete")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task 防伪令牌不对时不改并提示重试()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var menuId = await SeedAsync(site, "主导航", "首页");
        var response = await site.FormAsync(
            MenuActionEndpoints.MenuPath,
            Fields(("action", "save"), ("menu", Str(menuId)), ("name", "改掉了"), ("returnUrl", AdminPaths.Menus + "?menu=" + Str(menuId))),
            site.Admin,
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(("error", "表单已过期，请重试。"), Flash(response));
        Assert.Equal("主导航", (await ReadAsync(site, menuId)).Name);
    }

    private static string Str(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Str(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>建一个菜单，菜单项都是自定义链接（标签就是给的名字）。</summary>
    private static async Task<long> SeedAsync(AdminSite site, string name, params string[] labels)
    {
        await using var scope = site.Site.CreateScope();
        var menus = scope.ServiceProvider.GetRequiredService<IMenuStore>();
        var result = await menus.SaveAsync(
            new MenuDraft
            {
                Name = name,
                Items = [.. labels.Select(static l => new MenuItemDraft(MenuItemKinds.Url) { Label = l, Url = "/" + l })],
            },
            Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Menu!.Id;
    }

    private static async Task<Menu> ReadAsync(AdminSite site, long id)
    {
        await using var scope = site.Site.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IMenuStore>().GetAsync(id, Ct))!;
    }

    private static async Task<long> OnlyMenuAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        var all = await scope.ServiceProvider.GetRequiredService<IMenuStore>().AllAsync(Ct);
        return Assert.Single(all).Id;
    }

    /// <summary>照页面上那张「保存菜单」表单提交：不给 structure 时按库里现在的样子带上整棵结构。</summary>
    private static async Task<TestResponse> SaveStructureAsync(
        AdminSite site,
        string token,
        string cookie,
        long menuId,
        (string Key, int Depth, (string Kind, string? Target)? Pending)[]? structure = null,
        (string Name, string Value)[]? extra = null,
        string? move = null,
        string? remove = null)
    {
        var menu = await ReadAsync(site, menuId);
        structure ??= [.. MenuEditorService.Flatten(menu).Select(static f => (f.Key, f.Depth, ((string Kind, string? Target)?)null))];
        var fields = new List<(string Name, string Value)>
        {
            ("action", "save"),
            ("menu", Str(menuId)),
            ("version", Str(menu.Version)),
            ("name", menu.Name),
            ("structure", "1"),
            ("returnUrl", AdminPaths.Menus + "?menu=" + Str(menuId)),
            ("__RequestVerificationToken", token),
        };
        foreach (var (key, depth, pending) in structure)
        {
            fields.Add(("order", key));
            fields.Add(("depth." + key, Str(depth)));
            if (pending is { } added)
            {
                fields.Add(("kind." + key, added.Kind));
                if (added.Target is { } target)
                {
                    fields.Add(("target." + key, target));
                }
            }
        }

        if (extra is not null)
        {
            fields.AddRange(extra);
        }

        if (move is not null)
        {
            fields.Add(("move", move));
        }

        if (remove is not null)
        {
            fields.Add(("remove", remove));
        }

        return await site.FormAsync(MenuActionEndpoints.MenuPath, Fields([.. fields]), site.Admin, Cookie(cookie), Ct);
    }

    /// <summary>没有脚本时点「移动至」里的一个按钮，断言成功。</summary>
    private static async Task MoveAsync(AdminSite site, string token, string cookie, long menuId, string move)
    {
        var response = await SaveStructureAsync(site, token, cookie, menuId, move: move);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.DoesNotContain("error=", response.Headers.Location.ToString(), StringComparison.Ordinal);
    }

    /// <summary>加一项并断言加完有几项。</summary>
    private static async Task AddAsync(AdminSite site, string token, string cookie, long menuId, int expected, params (string Name, string Value)[] fields)
    {
        var version = (await ReadAsync(site, menuId)).Version;
        var all = new List<(string Name, string Value)>(fields)
        {
            ("menu", Str(menuId)),
            ("version", Str(version)),
            ("returnUrl", AdminPaths.Menus + "?menu=" + Str(menuId)),
            ("__RequestVerificationToken", token),
        };
        var response = await site.FormAsync(MenuActionEndpoints.MenuPath, Fields([.. all]), site.Admin, Cookie(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(("success", "已加入菜单。"), Flash(response));
        Assert.Equal(expected, (await ReadAsync(site, menuId)).Items.Count);
    }

    /// <summary>把菜单项树拍成一行（深一层加一个 <c>-</c>），方便断言顺序与层级。</summary>
    private static string Outline(Menu menu)
    {
        var parts = new List<string>();
        Walk(null, 0);
        return string.Join(" / ", parts);

        void Walk(long? parentId, int depth)
        {
            foreach (var item in menu.Items.Where(i => i.ParentId == parentId).OrderBy(static i => i.SortOrder))
            {
                parts.Add(new string('-', depth) + (item.Label.Length > 0 ? item.Label : item.Kind + "#" + Str(item.TargetId ?? 0)));
                Walk(item.Id, depth + 1);
            }
        }
    }

    /// <summary>以某个身份 GET 一个后台页取防伪令牌与 cookie（令牌绑身份）。</summary>
    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site, ClaimsPrincipal user, string path = "/admin/menus")
    {
        var page = await site.GetAsync(path, user, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, cookie);
    }

    private static Dictionary<string, string> Cookie(string cookie) =>
        new(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

    /// <summary>读闪存 cookie：色调与文字。</summary>
    private static (string Tone, string Text) Flash(TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    private static List<KeyValuePair<string, string>> Fields(params (string Name, string Value)[] fields) =>
        [.. fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value))];

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
