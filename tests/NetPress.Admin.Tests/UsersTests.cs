using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using NetPress.Admin.Endpoints;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Admin.Tests;

/// <summary>用户列表页（照 WordPress users.php）：列、按角色的视图链接、搜索、批量删除与「将角色变更为…」、删除确认页、删除动作端点、按能力的 403。</summary>
public sealed partial class UsersTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 管理员看到全部用户与角色徽标()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync("/admin/users", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">用户</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<title>用户 · ", html, StringComparison.Ordinal);
        foreach (var name in new[] { "admin", "editor", "author", "subscriber" })
        {
            Assert.Contains(name + "显示名", html, StringComparison.Ordinal);
            Assert.Contains($">{name}</a>", html, StringComparison.Ordinal);
            Assert.Contains(name + "@example.com", html, StringComparison.Ordinal);
        }

        // 视图链接按角色（用角色的显示名，带人数）
        Assert.Contains("全部<span class=\"np-views__count\">（5）</span>", html, StringComparison.Ordinal);
        Assert.Contains("管理员<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);
        Assert.Contains("编辑<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);
        Assert.Contains("订阅者<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);

        // 当前用户没有删除自己的入口
        var self = await site.Site.Users.FindByNameAsync("admin", Ct);
        Assert.NotNull(self);
        Assert.DoesNotContain($"?delete={self.Id}", html, StringComparison.Ordinal);

        // 行操作：编辑进 P13；其他人可删（链接打开对话框）
        var editor = await site.Site.Users.FindByNameAsync("editor", Ct);
        Assert.NotNull(editor);
        Assert.Contains($"href=\"/admin/users/{editor.Id}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/users?delete={editor.Id}\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/users/new\"", html, StringComparison.Ordinal);

        // 筛选是 GET 表单：搜索框与角色下拉
        Assert.Contains("<form method=\"get\" action=\"/admin/users\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"q\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/users?role=administrator\"", html, StringComparison.Ordinal);
        // 勾选列 + 批量操作（删除）+「将角色变更为…」+「更改」（上下两组，下面的同步到上面）；行操作多一个「查看」（作者归档）
        Assert.Contains("data-np-check-all=\"np-users-actions\"", html, StringComparison.Ordinal);
        Assert.Contains($"name=\"ids\" value=\"{editor.Id}\" form=\"np-users-actions\"", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"delete\">删除</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value>将角色变更为", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"none\">—这个站点没有任何用户角色—</option>", html, StringComparison.Ordinal);
        Assert.Contains("name=\"changeit\" value=\"1\" data-np-bulk-apply=\"np-new-role\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-bulk-mirror=\"np-new-role\"", html, StringComparison.Ordinal);
        Assert.Contains(">查看</a>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 搜索与角色筛选各自只留下匹配的用户()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var search = await site.GetAsync("/admin/users?q=author", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, search.StatusCode);
        Assert.Contains("author显示名", search.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("editor显示名", search.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("subscriber显示名", search.Body, StringComparison.Ordinal);
        // 标题旁的「搜索结果：」
        Assert.Contains("搜索结果：<strong>author</strong>", search.Body, StringComparison.Ordinal);

        var role = await site.GetAsync("/admin/users?role=editor", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, role.StatusCode);
        Assert.Contains("editor显示名", role.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("author显示名", role.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("admin@example.com", role.Body, StringComparison.Ordinal);

        var none = await site.GetAsync("/admin/users?q=没有这个人", site.Admin, Ct);
        Assert.Contains("未找到用户。", none.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 删除确认页要选接收内容的用户且不含被删的人自己()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = await site.Site.Users.FindByNameAsync("author", Ct);
        Assert.NotNull(author);
        var response = await site.GetAsync($"/admin/users?delete={author.Id}", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        // 整页换成删除确认页（照 users.php?action=delete）：这一页本身就是确认，confirm 随表单带上
        Assert.Contains("<h1 class=\"np-h1\">删除用户</h1>", html, StringComparison.Ordinal);
        Assert.Contains("您已指定删除此用户：", html, StringComparison.Ordinal);
        Assert.Contains("<strong>author</strong>", html, StringComparison.Ordinal);
        Assert.Contains($"action=\"{UserActionEndpoints.UsersPath}\"", html, StringComparison.Ordinal);
        Assert.Contains("将所有内容归属给：", html, StringComparison.Ordinal);
        Assert.Contains("name=\"reassignTo\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"confirm\" value=\"1\"", html, StringComparison.Ordinal);
        Assert.Contains(">确认删除<", html, StringComparison.Ordinal);
        Assert.DoesNotContain("pg-users__table", html, StringComparison.Ordinal);
        Assert.Contains($"name=\"ids\" value=\"{author.Id}\"", html, StringComparison.Ordinal);

        // 转移下拉里有其他用户，没有被删的人自己
        var select = ReassignSelectPattern().Match(html);
        Assert.True(select.Success);
        var options = OptionPattern().Matches(select.Value).Select(static m => m.Groups[1].Value).Where(static v => v.Length > 0).ToList();
        Assert.Equal(4, options.Count);   // 管理员、编辑、订阅者、投稿者
        Assert.DoesNotContain(author.Id.ToString(CultureInfo.InvariantCulture), options);
        var editor = await site.Site.Users.FindByNameAsync("editor", Ct);
        Assert.NotNull(editor);
        Assert.Contains(editor.Id.ToString(CultureInfo.InvariantCulture), options);

        // 删自己：不给确认页，还是列表
        var self = await site.Site.Users.FindByNameAsync("admin", Ct);
        Assert.NotNull(self);
        var mine = await site.GetAsync($"/admin/users?delete={self.Id}", site.Admin, Ct);
        Assert.DoesNotContain("删除用户</h1>", mine.Body, StringComparison.Ordinal);
        Assert.Contains("pg-users__table", mine.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 删除用户把内容转给别人并回到列表()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = await site.Site.Users.FindByNameAsync("author", Ct);
        var editor = await site.Site.Users.FindByNameAsync("editor", Ct);
        Assert.NotNull(author);
        Assert.NotNull(editor);

        var response = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = author.Id.ToString(CultureInfo.InvariantCulture),
            ["reassignTo"] = editor.Id.ToString(CultureInfo.InvariantCulture),
            ["confirm"] = "1",
            ["returnUrl"] = "/admin/users",
        });
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("/admin/users", response.Headers.Location.ToString());
        Assert.Contains(response.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal) && c.Contains("success", StringComparison.Ordinal));

        Assert.Null(await site.Site.Users.GetAsync(author.Id, Ct));
        var list = await site.GetAsync("/admin/users", site.Admin, Ct);
        Assert.DoesNotContain("author显示名", list.Body, StringComparison.Ordinal);
        Assert.Contains("editor显示名", list.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 删除时缺接收者或没勾确认都不删()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = await site.Site.Users.FindByNameAsync("author", Ct);
        var editor = await site.Site.Users.FindByNameAsync("editor", Ct);
        Assert.NotNull(author);
        Assert.NotNull(editor);
        var id = author.Id.ToString(CultureInfo.InvariantCulture);

        var noTarget = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = id,
            ["reassignTo"] = "",
            ["confirm"] = "1",
            ["returnUrl"] = "/admin/users",
        });
        Assert.Equal(StatusCodes.Status302Found, noTarget.StatusCode);
        AssertFlashError(noTarget);
        Assert.NotNull(await site.Site.Users.GetAsync(author.Id, Ct));

        var noConfirm = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = id,
            ["reassignTo"] = editor.Id.ToString(CultureInfo.InvariantCulture),
            ["returnUrl"] = "/admin/users",
        });
        // 没有 confirm（批量「删除」）：先去确认页，不删
        Assert.Equal(StatusCodes.Status302Found, noConfirm.StatusCode);
        Assert.Equal($"/admin/users?delete={id}", noConfirm.Headers.Location.ToString());
        Assert.NotNull(await site.Site.Users.GetAsync(author.Id, Ct));
    }

    [Fact]
    public async Task 批量改角色跳过自己批量删除先到确认页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var self = await site.Site.Users.FindByNameAsync("admin", Ct);
        var author = await site.Site.Users.FindByNameAsync("author", Ct);
        var subscriber = await site.Site.Users.FindByNameAsync("subscriber", Ct);
        var editor = await site.Site.Users.FindByNameAsync("editor", Ct);
        Assert.NotNull(self);
        Assert.NotNull(author);
        Assert.NotNull(subscriber);
        Assert.NotNull(editor);
        static string Id(NetPress.Users.User user) => user.Id.ToString(CultureInfo.InvariantCulture);

        // 「将角色变更为…编辑」+「更改」：作者、订阅者都成了编辑
        var promoted = await PostList(site, [("changeit", "1"), ("newRole", "editor"), ("ids", Id(author)), ("ids", Id(subscriber)), ("returnUrl", "/admin/users")]);
        Assert.Equal(StatusCodes.Status302Found, promoted.StatusCode);
        Assert.Contains(promoted.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal) && c.Contains("success", StringComparison.Ordinal));
        Assert.Equal(["editor"], (await site.Site.Users.GetAsync(author.Id, Ct))!.Roles);
        Assert.Equal(["editor"], (await site.Site.Users.GetAsync(subscriber.Id, Ct))!.Roles);

        // 勾了自己：自己的不改，提示出错；没有角色（none）清空
        var mine = await PostList(site, [("changeit", "1"), ("newRole", "none"), ("ids", Id(self)), ("ids", Id(author)), ("returnUrl", "/admin/users")]);
        AssertFlashError(mine);
        Assert.Contains("administrator", (await site.Site.Users.GetAsync(self.Id, Ct))!.Roles);
        Assert.Empty((await site.Site.Users.GetAsync(author.Id, Ct))!.Roles);

        // 不认识的角色：不改
        var bad = await PostList(site, [("changeit", "1"), ("newRole", "no-such-role"), ("ids", Id(subscriber)), ("returnUrl", "/admin/users")]);
        AssertFlashError(bad);
        Assert.Equal(["editor"], (await site.Site.Users.GetAsync(subscriber.Id, Ct))!.Roles);

        // 批量删除：先去确认页（两个人 + 自己），确认页说明当前用户不会被删除
        var bulk = await PostList(site, [("action", "delete"), ("ids", Id(author)), ("ids", Id(subscriber)), ("ids", Id(self)), ("returnUrl", "/admin/users")]);
        Assert.Equal(StatusCodes.Status302Found, bulk.StatusCode);
        var confirmUrl = bulk.Headers.Location.ToString();
        Assert.StartsWith("/admin/users?delete=", confirmUrl, StringComparison.Ordinal);
        var page = await site.GetAsync(confirmUrl, site.Admin, Ct);
        Assert.Contains("您已指定删除下列用户：", page.Body, StringComparison.Ordinal);
        Assert.Contains("当前用户不会被删除。", page.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"ids\" value=\"{author.Id}\"", page.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"ids\" value=\"{subscriber.Id}\"", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain($"name=\"ids\" value=\"{self.Id}\"", page.Body, StringComparison.Ordinal);

        // 确认：两个都删了，内容归给编辑；自己还在
        var done = await PostList(site, [("action", "delete"), ("confirm", "1"), ("ids", Id(author)), ("ids", Id(subscriber)), ("reassignTo", Id(editor)), ("returnUrl", "/admin/users")]);
        Assert.Equal(StatusCodes.Status302Found, done.StatusCode);
        Assert.Null(await site.Site.Users.GetAsync(author.Id, Ct));
        Assert.Null(await site.Site.Users.GetAsync(subscriber.Id, Ct));
        Assert.NotNull(await site.Site.Users.GetAsync(self.Id, Ct));
    }

    [Fact]
    public async Task 不能删除自己()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var self = await site.Site.Users.FindByNameAsync("admin", Ct);
        var editor = await site.Site.Users.FindByNameAsync("editor", Ct);
        Assert.NotNull(self);
        Assert.NotNull(editor);

        var response = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = self.Id.ToString(CultureInfo.InvariantCulture),
            ["reassignTo"] = editor.Id.ToString(CultureInfo.InvariantCulture),
            ["confirm"] = "1",
            ["returnUrl"] = "/admin/users",
        });
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        AssertFlashError(response);
        Assert.NotNull(await site.Site.Users.GetAsync(self.Id, Ct));
        Assert.Contains("admin显示名", (await site.GetAsync("/admin/users", site.Admin, Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有能力的人打不开也删不了()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var page = await site.GetAsync("/admin/users", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, page.StatusCode);
        Assert.Contains("没有权限打开这一页", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("author@example.com", page.Body, StringComparison.Ordinal);

        // 动作端点自己也判能力：编辑没有 users:delete
        var author = await site.Site.Users.FindByNameAsync("author", Ct);
        var subscriber = await site.Site.Users.FindByNameAsync("subscriber", Ct);
        Assert.NotNull(author);
        Assert.NotNull(subscriber);
        var response = await Post(site, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "delete",
            ["id"] = author.Id.ToString(CultureInfo.InvariantCulture),
            ["reassignTo"] = subscriber.Id.ToString(CultureInfo.InvariantCulture),
            ["confirm"] = "1",
            ["returnUrl"] = "/admin/users",
        }, asEditor: true);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        AssertFlashError(response);
        Assert.NotNull(await site.Site.Users.GetAsync(author.Id, Ct));

        // 匿名：401
        var anonymous = await site.FormAsync(UserActionEndpoints.UsersPath, new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = "delete" }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task 防伪令牌不对时不删并提示重试()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = await site.Site.Users.FindByNameAsync("author", Ct);
        var editor = await site.Site.Users.FindByNameAsync("editor", Ct);
        Assert.NotNull(author);
        Assert.NotNull(editor);
        var response = await site.FormAsync(
            UserActionEndpoints.UsersPath,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["action"] = "delete",
                ["id"] = author.Id.ToString(CultureInfo.InvariantCulture),
                ["reassignTo"] = editor.Id.ToString(CultureInfo.InvariantCulture),
                ["confirm"] = "1",
                ["returnUrl"] = "/admin/users",
            },
            site.Admin,
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        AssertFlashError(response);
        Assert.NotNull(await site.Site.Users.GetAsync(author.Id, Ct));
    }

    private static void AssertFlashError(TestResponse response) =>
        Assert.Contains(response.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal) && c.Contains("error", StringComparison.Ordinal));

    /// <summary>带防伪令牌提交用户动作：先以同一身份 GET 一个后台页取令牌与 cookie（令牌绑身份）。</summary>
    private static async Task<TestResponse> Post(AdminSite site, Dictionary<string, string> fields, bool asEditor = false)
    {
        var user = asEditor ? site.Editor : site.Admin;
        var page = await site.GetAsync(asEditor ? "/admin" : "/admin/users", user, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        fields["__RequestVerificationToken"] = token;
        return await site.FormAsync(
            UserActionEndpoints.UsersPath,
            fields,
            user,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie },
            Ct);
    }

    /// <summary>同名多值（ids）：自己拼字段列表提交。</summary>
    private static async Task<TestResponse> PostList(AdminSite site, IReadOnlyList<(string Name, string Value)> fields)
    {
        var page = await site.GetAsync("/admin/users", site.Admin, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return await site.Site.SendAsync(new TestRequest(UserActionEndpoints.UsersPath)
        {
            Method = "POST",
            User = site.Admin,
            Body = string.Join('&', fields.Append((Name: "__RequestVerificationToken", Value: token)).Select(static f => Uri.EscapeDataString(f.Name) + "=" + Uri.EscapeDataString(f.Value))),
            ContentType = "application/x-www-form-urlencoded",
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie },
        }, Ct);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("<select[^>]*name=\"reassignTo\"[\\s\\S]*?</select>")]
    private static partial Regex ReassignSelectPattern();

    [GeneratedRegex("<option value=\"(\\d*)\"")]
    private static partial Regex OptionPattern();
}
