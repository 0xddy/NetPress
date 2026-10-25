using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Endpoints;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Menus;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Admin.Tests;

/// <summary>菜单页（35 P09）：菜单的新建 / 改名 / 删除、三种添加项、菜单项树的四种挪动与移除、位置分配、能力与防伪。</summary>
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
        Assert.Contains("pg-menus__tree", tree.Body, StringComparison.Ordinal);
        Assert.Contains("<span class=\"pg-menus__label\">武功山露营</span>", tree.Body, StringComparison.Ordinal);
        Assert.Contains("<span class=\"pg-menus__label\">装备</span>", tree.Body, StringComparison.Ordinal);
        Assert.Contains("分组标题", tree.Body, StringComparison.Ordinal);
        // 「移动至」在每项的设置区里；没展开的都带 hidden（有脚本时就地 slideDown，同 WordPress nav-menu.js）
        Assert.Matches("<div class=\"pg-menus__settings\" id=\"np-menu-settings-[0-9]+\" hidden", tree.Body);
        Assert.DoesNotMatch("<div class=\"pg-menus__settings\" id=\"np-menu-settings-[0-9]+\">", tree.Body);
        var first = menu.Items.OrderBy(static i => i.SortOrder).First().Id;
        var open = await site.GetAsync(AdminPaths.Menus + "?menu=" + Str(menuId) + "&item=" + Str(first), site.Admin, Ct);
        Assert.Contains("<div class=\"pg-menus__settings\" id=\"np-menu-settings-" + Str(first) + "\">", open.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"move-down:" + Str(first) + "\"", open.Body, StringComparison.Ordinal);
        Assert.Contains(">移动至</legend>", open.Body, StringComparison.Ordinal);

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
    public async Task 上移下移与升降级后结构正确()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var menuId = await SeedAsync(site, "主导航", "首页", "装备", "路线");
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var items = (await ReadAsync(site, menuId)).Items.OrderBy(static i => i.SortOrder).ToList();
        var home = items[0].Id;
        var gear = items[1].Id;
        var route = items[2].Id;

        // 下移「首页」：首页与装备换位
        await ActAsync(site, token, cookie, menuId, "move-down:" + Str(home));
        Assert.Equal("装备 / 首页 / 路线", Outline(await ReadAsync(site, menuId)));

        // 降级「首页」：成为上一个兄弟「装备」的最后一个子项
        await ActAsync(site, token, cookie, menuId, "demote:" + Str(home));
        Assert.Equal("装备 / -首页 / 路线", Outline(await ReadAsync(site, menuId)));

        // 再降级「路线」：成为「装备」的子项，排在「首页」后面
        await ActAsync(site, token, cookie, menuId, "demote:" + Str(route));
        Assert.Equal("装备 / -首页 / -路线", Outline(await ReadAsync(site, menuId)));

        // 子项里上移「路线」
        await ActAsync(site, token, cookie, menuId, "move-up:" + Str(route));
        Assert.Equal("装备 / -路线 / -首页", Outline(await ReadAsync(site, menuId)));

        // 升级「路线」：回到顶层，排在「装备」后面
        await ActAsync(site, token, cookie, menuId, "promote:" + Str(route));
        Assert.Equal("装备 / -首页 / 路线", Outline(await ReadAsync(site, menuId)));

        // 挪不动的都给一句原因，菜单不变
        foreach (var action in new[] { "move-up:" + Str(gear), "promote:" + Str(gear), "demote:" + Str(gear) })
        {
            var refused = await site.FormAsync(
                MenuActionEndpoints.MenuPath,
                Fields(("action", action), ("menu", Str(menuId)), ("version", Str((await ReadAsync(site, menuId)).Version)), ("returnUrl", AdminPaths.Menus + "?menu=" + Str(menuId)), ("__RequestVerificationToken", token)),
                site.Admin,
                Cookie(cookie),
                Ct);
            Assert.Contains("error=", refused.Headers.Location.ToString(), StringComparison.Ordinal);
        }

        Assert.Equal("装备 / -首页 / 路线", Outline(await ReadAsync(site, menuId)));
        var page = await site.GetAsync(AdminPaths.Menus + "?menu=" + Str(menuId) + "&item=" + Str(gear), site.Admin, Ct);
        // 第一项不能上移、不能升级
        var moveUp = Regex.Match(page.Body, "<button[^>]*value=\"move-up:" + Str(gear) + "\"[^>]*>").Value;
        Assert.Matches(@"\sdisabled(?:[\s=>])", moveUp);
    }

    [Fact]
    public async Task 改标签与移除项()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var menuId = await SeedAsync(site, "主导航", "首页", "装备");
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var items = (await ReadAsync(site, menuId)).Items.OrderBy(static i => i.SortOrder).ToList();
        var home = items[0].Id;
        var gear = items[1].Id;
        await ActAsync(site, token, cookie, menuId, "demote:" + Str(gear));

        // 展开那一项：编辑表单带标签与地址
        var open = await site.GetAsync(AdminPaths.Menus + "?menu=" + Str(menuId) + "&item=" + Str(home), site.Admin, Ct);
        Assert.Contains("id=\"np-menu-item-" + Str(home) + "\"", open.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"edit:" + Str(home) + "\"", open.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-menu-item-label-" + Str(home) + "\"", open.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-menu-item-url-" + Str(home) + "\"", open.Body, StringComparison.Ordinal);

        var edited = await site.FormAsync(
            MenuActionEndpoints.MenuPath,
            Fields(
                ("action", "edit:" + Str(home)),
                ("menu", Str(menuId)),
                ("version", Str((await ReadAsync(site, menuId)).Version)),
                ("label", "回首页"),
                ("url", "/start"),
                ("returnUrl", AdminPaths.Menus + "?menu=" + Str(menuId) + "&item=" + Str(home)),
                ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, edited.StatusCode);
        Assert.Equal(("success", "已保存。"), Flash(edited));
        var changed = (await ReadAsync(site, menuId)).Items.Single(i => i.Id == home);
        Assert.Equal("回首页", changed.Label);
        Assert.Equal("/start", changed.Url);

        // 移除「回首页」：子项「装备」升一级顶上它的位置
        await ActAsync(site, token, cookie, menuId, "remove:" + Str(home));
        var menu = await ReadAsync(site, menuId);
        Assert.Equal("装备", Outline(menu));
        Assert.DoesNotContain(menu.Items, i => i.Id == home);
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
        Assert.Contains("现在挂着「页脚菜单」，保存后替换。", page.Body, StringComparison.Ordinal);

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
        Assert.Equal(("success", "已保存。"), Flash(response));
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

    /// <summary>发一个行上的动作（上移、降级、移除……），断言成功。</summary>
    private static async Task ActAsync(AdminSite site, string token, string cookie, long menuId, string action)
    {
        var version = (await ReadAsync(site, menuId)).Version;
        var response = await site.FormAsync(
            MenuActionEndpoints.MenuPath,
            Fields(
                ("action", action),
                ("menu", Str(menuId)),
                ("version", Str(version)),
                ("returnUrl", AdminPaths.Menus + "?menu=" + Str(menuId)),
                ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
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
