using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Endpoints;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>角色页（照 WordPress edit-tags.php / term.php 的范式）：角色列表与「添加角色」、编辑态的能力 form-table 与勾选状态、保存、新建 / 复制 / 删除（含转移用户）、管理员锁死保护、按能力的 403。</summary>
public sealed partial class RolesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 管理员看到角色列表与能力矩阵()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync("/admin/roles", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">角色</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<title>角色 · ", html, StringComparison.Ordinal);

        // 列表：五个核心角色与各自的用户数（点进用户列表）；左栏「添加角色」
        foreach (var label in new[] { "管理员", "编辑", "作者", "投稿者", "订阅者" })
        {
            Assert.Contains(label, html, StringComparison.Ordinal);
        }

        Assert.Contains("pg-roles__table", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/roles?role=editor\"", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/admin/users?role=administrator\">1</a>", html, StringComparison.Ordinal);
        Assert.Contains("添加角色", html, StringComparison.Ordinal);
        Assert.Contains("name=\"action\" value=\"create\"", html, StringComparison.Ordinal);

        // 复制 / 删除是行操作；预置角色不能删
        Assert.Contains("href=\"/admin/roles?copy=administrator\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/admin/roles?delete=administrator\"", html, StringComparison.Ordinal);
        Assert.Contains("预置角色不能删。", html, StringComparison.Ordinal);

        // 编辑态：按内容类型、分类法、媒体与评论、用户、站点分节的 form-table
        html = (await site.GetAsync("/admin/roles?role=administrator", site.Admin, Ct)).Body;
        Assert.Contains("<h1 class=\"np-h1\">编辑角色 管理员</h1>", html, StringComparison.Ordinal);

        Assert.Contains("pg-roles__group-title\">文章</span>", html, StringComparison.Ordinal);
        Assert.Contains("pg-roles__group-code\">content:post:*</span>", html, StringComparison.Ordinal);
        Assert.Contains("分类与标签", html, StringComparison.Ordinal);
        Assert.Contains("媒体、评论与内容安全", html, StringComparison.Ordinal);
        Assert.Contains("pg-roles__group-title\">站点</span>", html, StringComparison.Ordinal);
        Assert.Contains("新建文章", html, StringComparison.Ordinal);   // 能力说明来自注册表

        // 保存是提交到动作端点的整页表单
        Assert.Contains($"action=\"{RoleActionEndpoints.RolesPath}\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"action\" value=\"save\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"role\" value=\"administrator\"", html, StringComparison.Ordinal);
        Assert.Contains(">更新角色<", html, StringComparison.Ordinal);
        Assert.DoesNotContain("?delete=administrator", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 选中的角色决定矩阵的勾选状态()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = Boxes((await site.GetAsync("/admin/roles?role=author", site.Admin, Ct)).Body);
        Assert.True(Checked(author, "content:post:create"));
        Assert.True(Checked(author, "content:post:publish"));
        Assert.True(Checked(author, "media:upload"));
        Assert.False(Checked(author, "content:post:edit_others"));
        Assert.False(Checked(author, "users:create"));
        Assert.False(Checked(author, "site:settings"));

        var contributor = Boxes((await site.GetAsync("/admin/roles?role=contributor", site.Admin, Ct)).Body);
        Assert.True(Checked(contributor, "content:post:create"));
        Assert.False(Checked(contributor, "content:post:publish"));

        // 停用插件留下的能力：单独一节，灰显、不可改
        await using (var scope = site.Site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IRoleDirectory>().GrantAsync(CoreRoles.Author, ["acme:ghost"], Ct);
        }

        var stale = (await site.GetAsync("/admin/roles?role=author", site.Admin, Ct)).Body;
        Assert.Contains("pg-roles__group--off", stale, StringComparison.Ordinal);
        Assert.Contains("来源已停用", stale, StringComparison.Ordinal);
        Assert.Contains("acme:ghost", stale, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 保存按勾选改能力且不动没注册的能力()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        await using (var scope = site.Site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IRoleDirectory>().GrantAsync(CoreRoles.Author, ["acme:ghost"], Ct);
        }

        var response = await Post(site,
        [
            new("action", "save"),
            new("role", CoreRoles.Author),
            new("capabilities", "content:post:create"),
            new("capabilities", "content:post:edit"),
            new("capabilities", "terms:category:assign"),
            new("returnUrl", "/admin/roles?role=author"),
        ]);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("/admin/roles?role=author", response.Headers.Location.ToString());
        AssertFlash(response, "success");

        var role = await RoleAsync(site, CoreRoles.Author);
        Assert.Equal(["acme:ghost", "content:post:create", "content:post:edit", "terms:category:assign"], role.Capabilities.Order(StringComparer.Ordinal));

        var boxes = Boxes((await site.GetAsync("/admin/roles?role=author", site.Admin, Ct)).Body);
        Assert.True(Checked(boxes, "content:post:create"));
        Assert.False(Checked(boxes, "content:post:publish"));
        Assert.False(Checked(boxes, "media:upload"));
    }

    [Fact]
    public async Task 新建与复制角色()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // 左栏的「添加角色」表单；?copy= 时换成「复制角色」
        var dialog = (await site.GetAsync("/admin/roles?new=1", site.Admin, Ct)).Body;
        Assert.Contains("添加角色", dialog, StringComparison.Ordinal);
        Assert.Contains("name=\"action\" value=\"create\"", dialog, StringComparison.Ordinal);
        Assert.Contains("name=\"label\"", dialog, StringComparison.Ordinal);
        Assert.Contains("name=\"name\"", dialog, StringComparison.Ordinal);

        var copy = (await site.GetAsync("/admin/roles?copy=editor", site.Admin, Ct)).Body;
        Assert.Contains("复制角色「编辑」", copy, StringComparison.Ordinal);
        Assert.Contains("name=\"copyFrom\" value=\"editor\"", copy, StringComparison.Ordinal);

        var created = await Post(site, [new("action", "create"), new("name", "lead"), new("label", "主编"), new("returnUrl", "/admin/roles?new=1")]);
        Assert.Equal(StatusCodes.Status302Found, created.StatusCode);
        Assert.Equal("/admin/roles?role=lead", created.Headers.Location.ToString());
        AssertFlash(created, "success");
        Assert.Empty((await RoleAsync(site, "lead")).Capabilities);

        var copied = await Post(site, [new("action", "copy"), new("copyFrom", CoreRoles.Editor), new("name", "lead2"), new("label", "副主编"), new("returnUrl", "/admin/roles")]);
        Assert.Equal(StatusCodes.Status302Found, copied.StatusCode);
        var editor = await RoleAsync(site, CoreRoles.Editor);
        Assert.Equal(editor.Capabilities.Order(StringComparer.Ordinal), (await RoleAsync(site, "lead2")).Capabilities.Order(StringComparer.Ordinal));

        // 名字不合法、重复都不建
        var bad = await Post(site, [new("action", "create"), new("name", "Lead"), new("label", "大写"), new("returnUrl", "/admin/roles")]);
        AssertFlash(bad, "error");
        var duplicate = await Post(site, [new("action", "create"), new("name", "lead"), new("label", "又一个"), new("returnUrl", "/admin/roles")]);
        AssertFlash(duplicate, "error");
        var noLabel = await Post(site, [new("action", "create"), new("name", "lead3"), new("label", " "), new("returnUrl", "/admin/roles")]);
        AssertFlash(noLabel, "error");
        Assert.Null(await RoleAsync(site, "lead3", required: false));
    }

    [Fact]
    public async Task 删除角色时把用户转到别的角色()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        Assert.Equal(StatusCodes.Status302Found, (await Post(site, [new("action", "create"), new("name", "lead"), new("label", "主编"), new("returnUrl", "/admin/roles")])).StatusCode);
        var author = await site.Site.Users.FindByNameAsync("author", Ct);
        Assert.NotNull(author);
        await using (var scope = site.Site.CreateScope())
        {
            Assert.False((await scope.ServiceProvider.GetRequiredService<IUserDirectory>().SetRolesAsync(author.Id, ["lead"], Ct)).Vetoed);
        }

        // 有用户的角色：删除确认页要求选转到哪个角色
        var dialog = (await site.GetAsync("/admin/roles?delete=lead", site.Admin, Ct)).Body;
        Assert.Contains("<h1 class=\"np-h1\">删除角色</h1>", dialog, StringComparison.Ordinal);
        Assert.Contains("<strong>主编</strong>", dialog, StringComparison.Ordinal);
        Assert.Contains("name=\"reassignTo\"", dialog, StringComparison.Ordinal);
        Assert.Contains("name=\"confirm\" value=\"1\"", dialog, StringComparison.Ordinal);
        Assert.Contains("1 位用户在这个角色里", dialog, StringComparison.Ordinal);
        // 预置角色没有删除确认页
        Assert.DoesNotContain("删除角色</h1>", (await site.GetAsync("/admin/roles?delete=editor", site.Admin, Ct)).Body, StringComparison.Ordinal);

        // 没选接收角色、没勾确认都不删
        AssertFlash(await Post(site, [new("action", "delete"), new("role", "lead"), new("confirm", "1"), new("returnUrl", "/admin/roles")]), "error");
        AssertFlash(await Post(site, [new("action", "delete"), new("role", "lead"), new("reassignTo", CoreRoles.Subscriber), new("returnUrl", "/admin/roles")]), "error");
        Assert.NotNull(await RoleAsync(site, "lead", required: false));

        var deleted = await Post(site, [new("action", "delete"), new("role", "lead"), new("reassignTo", CoreRoles.Subscriber), new("confirm", "1"), new("returnUrl", "/admin/roles")]);
        Assert.Equal(StatusCodes.Status302Found, deleted.StatusCode);
        AssertFlash(deleted, "success");
        Assert.Null(await RoleAsync(site, "lead", required: false));
        var moved = await site.Site.Users.GetAsync(author.Id, Ct);
        Assert.NotNull(moved);
        Assert.Equal([CoreRoles.Subscriber], moved.Roles);

        // 预置角色删不掉
        AssertFlash(await Post(site, [new("action", "delete"), new("role", CoreRoles.Editor), new("confirm", "1"), new("returnUrl", "/admin/roles")]), "error");
        Assert.NotNull(await RoleAsync(site, CoreRoles.Editor, required: false));
    }

    [Fact]
    public async Task 列表里没有用户的角色就地删除()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        Assert.Equal(StatusCodes.Status302Found, (await Post(site, [new("action", "create"), new("name", "temp"), new("label", "临时"), new("returnUrl", "/admin/roles")])).StatusCode);
        Assert.Equal(StatusCodes.Status302Found, (await Post(site, [new("action", "create"), new("name", "busy"), new("label", "忙碌"), new("returnUrl", "/admin/roles")])).StatusCode);
        var author = await site.Site.Users.FindByNameAsync("author", Ct);
        Assert.NotNull(author);
        await using (var scope = site.Site.CreateScope())
        {
            Assert.False((await scope.ServiceProvider.GetRequiredService<IUserDirectory>().SetRolesAsync(author.Id, ["busy"], Ct)).Vetoed);
        }

        // 列表：没有用户的「删除」带 data-np-role-delete（脚本就地删），有用户的只是去确认页的链接
        var list = (await site.GetAsync("/admin/roles", site.Admin, Ct)).Body;
        Assert.Contains("data-np-roles=\"/admin/_actions/roles\"", list, StringComparison.Ordinal);
        Assert.Contains("data-np-role-delete=\"temp\"", list, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-role-delete=\"busy\"", list, StringComparison.Ordinal);

        // ajax=1：回 JSON，不写闪存
        var deleted = await Post(site, [new("action", "delete"), new("role", "temp"), new("ajax", "1")]);
        Assert.Equal(StatusCodes.Status200OK, deleted.StatusCode);
        Assert.Contains("\"ok\":true", deleted.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(deleted.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal));
        Assert.Null(await RoleAsync(site, "temp", required: false));

        // 有用户的、预置的：不删，回原因
        var busy = await Post(site, [new("action", "delete"), new("role", "busy"), new("ajax", "1")]);
        Assert.Contains("\"ok\":false", busy.Body, StringComparison.Ordinal);
        Assert.NotNull(await RoleAsync(site, "busy", required: false));
        Assert.Contains("\"ok\":false", (await Post(site, [new("action", "delete"), new("role", CoreRoles.Editor), new("ajax", "1")])).Body, StringComparison.Ordinal);
        Assert.NotNull(await RoleAsync(site, CoreRoles.Editor, required: false));

        // 编辑态改了没保存离开时提醒
        Assert.Contains("class=\"pg-roles-edit\" data-np-confirm-leave", (await site.GetAsync("/admin/roles?role=busy", site.Admin, Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 管理员的站点与改角色能力不能去掉()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var html = (await site.GetAsync("/admin/roles?role=administrator", site.Admin, Ct)).Body;
        var boxes = Boxes(html);
        foreach (var locked in new[] { "site:settings", "site:themes", "site:plugins", "site:diagnostics", "users:promote" })
        {
            Assert.True(Checked(boxes, locked));
            Assert.True(Disabled(boxes, locked));
            // 禁用的复选框不提交，所以带一个隐藏值
            Assert.Contains($"<input type=\"hidden\" name=\"capabilities\" value=\"{locked}\"", html, StringComparison.Ordinal);
        }

        Assert.False(Disabled(boxes, "content:post:create"));

        // 绕过页面直接提交也去不掉
        var response = await Post(site, [new("action", "save"), new("role", CoreRoles.Administrator), new("capabilities", "content:post:create"), new("returnUrl", "/admin/roles")]);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        AssertFlash(response, "error");
        var administrator = await RoleAsync(site, CoreRoles.Administrator);
        Assert.Contains("site:settings", administrator.Capabilities);
        Assert.Contains("users:promote", administrator.Capabilities);
    }

    [Fact]
    public async Task 没有改角色能力的人打不开也改不了()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var page = await site.GetAsync("/admin/roles", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, page.StatusCode);
        Assert.Contains("没有权限打开这一页", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("pg-roles__group", page.Body, StringComparison.Ordinal);

        var response = await Post(site, [new("action", "save"), new("role", CoreRoles.Author), new("returnUrl", "/admin/roles")], asEditor: true);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        AssertFlash(response, "error");
        Assert.Contains("content:post:publish", (await RoleAsync(site, CoreRoles.Author)).Capabilities);

        // 匿名 401；防伪令牌不对时不改
        var anonymous = await site.FormAsync(RoleActionEndpoints.RolesPath, [new("action", "save")], cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, anonymous.StatusCode);
        var forged = await site.FormAsync(
            RoleActionEndpoints.RolesPath,
            [new KeyValuePair<string, string>("action", "save"), new("role", CoreRoles.Author), new("returnUrl", "/admin/roles")],
            site.Admin,
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, forged.StatusCode);
        AssertFlash(forged, "error");
        Assert.Contains("content:post:publish", (await RoleAsync(site, CoreRoles.Author)).Capabilities);
    }

    private static async Task<Role> RoleAsync(AdminSite site, string name, bool required = true)
    {
        await using var scope = site.Site.CreateScope();
        var role = await scope.ServiceProvider.GetRequiredService<IRoleDirectory>().FindAsync(name, Ct);
        if (required)
        {
            Assert.NotNull(role);
        }

        return role!;
    }

    private static void AssertFlash(TestResponse response, string tone) =>
        Assert.Contains(response.Headers.SetCookie, c => c!.Contains("np_flash=", StringComparison.Ordinal) && c.Contains(tone, StringComparison.Ordinal));

    /// <summary>页面里全部能力复选框：能力名 → 这个 <c>input</c> 标签。</summary>
    private static Dictionary<string, string> Boxes(string html)
    {
        var boxes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var match in CheckboxPattern().Matches(html).Cast<Match>())
        {
            if (ValuePattern().Match(match.Value) is { Success: true } value)
            {
                boxes[value.Groups[1].Value] = match.Value;
            }
        }

        return boxes;
    }

    private static bool Checked(Dictionary<string, string> boxes, string capability)
    {
        Assert.True(boxes.ContainsKey(capability), $"页面里没有能力 {capability} 的复选框");
        return boxes[capability].Contains(" checked", StringComparison.Ordinal);
    }

    private static bool Disabled(Dictionary<string, string> boxes, string capability) =>
        boxes[capability].Contains(" disabled", StringComparison.Ordinal);

    /// <summary>带防伪令牌提交角色动作：先以同一身份 GET 一个后台页取令牌与 cookie（令牌绑身份）。</summary>
    private static async Task<TestResponse> Post(AdminSite site, List<KeyValuePair<string, string>> fields, bool asEditor = false)
    {
        var user = asEditor ? site.Editor : site.Admin;
        var page = await site.GetAsync(asEditor ? "/admin" : "/admin/roles", user, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return await site.FormAsync(
            RoleActionEndpoints.RolesPath,
            [.. fields, new KeyValuePair<string, string>("__RequestVerificationToken", token)],
            user,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie },
            Ct);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("<input type=\"checkbox\"[^>]*name=\"capabilities\"[^>]*>")]
    private static partial Regex CheckboxPattern();

    [GeneratedRegex("value=\"([^\"]+)\"")]
    private static partial Regex ValuePattern();
}
