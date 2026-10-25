using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data.Entities;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>用户编辑 / 新建页（照 WordPress user-edit.php / user-new.php）：静态表单由 Blazor 表单处理接 POST；新建、改资料、角色（要 users:promote，改自己的不行）、重置密码、解锁、按能力的 403。</summary>
public sealed partial class UserEditTests
{
    private const string NewPath = "/admin/users/new";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 管理员打开新建页与编辑页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var fresh = await site.GetAsync(NewPath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, fresh.StatusCode);
        Assert.Contains("<title>添加用户 · ", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"userName\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"email\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"password\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"passwordConfirm\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"avatarMediaId\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"roles.present\"", fresh.Body, StringComparison.Ordinal);
        // 「发送用户通知」缺省勾上，放在密码之后、角色之前（同 WordPress user-new.php）
        Assert.Contains("name=\"send_user_notification\" checked", fresh.Body, StringComparison.Ordinal);
        Assert.Contains("向新用户发送关于账户的电子邮件", fresh.Body, StringComparison.Ordinal);
        Assert.True(fresh.Body.IndexOf("name=\"passwordConfirm\"", StringComparison.Ordinal) < fresh.Body.IndexOf("name=\"send_user_notification\"", StringComparison.Ordinal));
        Assert.True(fresh.Body.IndexOf("name=\"send_user_notification\"", StringComparison.Ordinal) < fresh.Body.IndexOf("name=\"roles.present\"", StringComparison.Ordinal));
        Assert.Contains("name=\"roles\" value=\"administrator\"", fresh.Body, StringComparison.Ordinal);
        Assert.Contains(">添加用户<", fresh.Body, StringComparison.Ordinal);
        // 新建没有版本号、没有重置密码与账户状态
        Assert.DoesNotContain("name=\"version\"", fresh.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"newPassword\"", fresh.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("账户状态", fresh.Body, StringComparison.Ordinal);

        var author = (await site.Site.Users.FindByNameAsync("author", Ct))!;
        var edit = await site.GetAsync($"/admin/users/{author.Id}", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, edit.StatusCode);
        Assert.Contains("<title>编辑用户 · ", edit.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"id\" value=\"{author.Id}\"", edit.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"version\"", edit.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"author\"", edit.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"author显示名\"", edit.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"newPassword\"", edit.Body, StringComparison.Ordinal);
        Assert.Contains("账户状态", edit.Body, StringComparison.Ordinal);
        Assert.Contains("正常", edit.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/users?delete={author.Id}\"", edit.Body, StringComparison.Ordinal);
        Assert.Contains("/author/", edit.Body, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"np-h1\">编辑用户 author显示名</h1>", edit.Body, StringComparison.Ordinal);
        Assert.Contains(">更新用户<", edit.Body, StringComparison.Ordinal);
        Assert.Contains("用户名不可更改。", edit.Body, StringComparison.Ordinal);
        // 登录名只读，所以不作为字段提交
        Assert.DoesNotContain("name=\"userName\"", edit.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"password\"", edit.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"send_user_notification\"", edit.Body, StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/users/987654", site.Admin, Ct)).StatusCode);
    }

    [Fact]
    public async Task 新建用户带角色并能用新密码登录()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (fields, headers) = await FormAsync(
            site,
            NewPath,
            site.Admin,
            ("action", "save"),
            ("userName", "林舟"),
            ("email", "linzhou@example.com"),
            ("displayName", "林舟"),
            ("bio", "主要写行程和路线规划。"),
            ("password", "trail-pass-7"),
            ("passwordConfirm", "trail-pass-7"),
            ("roles.present", "1"),
            ("roles", "editor"));
        var created = await site.FormAsync(NewPath, fields, site.Admin, headers, Ct);
        Redirected(created);
        Assert.Equal("已添加。", Flash(created).Text);

        var saved = await site.Site.Users.FindByNameAsync("林舟", Ct);
        Assert.NotNull(saved);
        Assert.Equal($"/admin/users/{saved.Id}", PathOf(created.Headers.Location));
        Assert.Equal("林舟", saved.DisplayName);
        Assert.Equal("linzhou@example.com", saved.Email);
        Assert.Equal("主要写行程和路线规划。", saved.Bio);
        Assert.Equal(CoreRoles.Editor, Assert.Single(saved.Roles));
        Assert.NotEmpty(saved.Slug);
        Assert.NotNull(await site.Site.Users.CheckPasswordAsync("林舟", "trail-pass-7", Ct));
    }

    [Fact]
    public async Task 新建页的角色缺省勾上常规选项里的默认角色()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        Assert.Contains("name=\"roles\" value=\"subscriber\" checked", (await site.GetAsync(NewPath, site.Admin, Ct)).Body, StringComparison.Ordinal);

        await using (var scope = site.Site.CreateScope())
        {
            var general = scope.ServiceProvider.GetRequiredService<NetPress.Settings.IGeneralSettings>();
            await general.SaveAsync((await general.GetAsync(Ct)) with { DefaultRole = CoreRoles.Author }, Ct);
        }

        var body = (await site.GetAsync(NewPath, site.Admin, Ct)).Body;
        Assert.Contains("name=\"roles\" value=\"author\" checked", body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"roles\" value=\"subscriber\" checked", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 勾了发送用户通知就给新用户发设密码的邮件()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (fields, headers) = await FormAsync(
            site,
            NewPath,
            site.Admin,
            ("action", "save"),
            ("userName", "新同事"),
            ("email", "xin@example.com"),
            ("password", "trail-pass-7"),
            ("passwordConfirm", "trail-pass-7"),
            ("send_user_notification", "on"));
        Redirected(await site.FormAsync(NewPath, fields, site.Admin, headers, Ct));

        var created = (await site.Site.Users.FindByNameAsync("新同事", Ct))!;
        var mail = await NewUserMailAsync(site);
        Assert.NotNull(mail);
        Assert.Contains("X-NetPress-Mail: new-user", mail, StringComparison.Ordinal);
        Assert.Contains("xin@example.com", mail, StringComparison.Ordinal);
        Assert.Contains($"/admin/reset-password?uid={created.Id}&token=", mail, StringComparison.Ordinal);

        // 没勾就不发
        var (silent, headers2) = await FormAsync(
            site,
            NewPath,
            site.Admin,
            ("action", "save"),
            ("userName", "不打扰"),
            ("email", "quiet@example.com"),
            ("password", "trail-pass-7"),
            ("passwordConfirm", "trail-pass-7"));
        Redirected(await site.FormAsync(NewPath, silent, site.Admin, headers2, Ct));
        Assert.DoesNotContain("quiet@example.com", await AllMailAsync(site), StringComparison.Ordinal);
    }

    /// <summary>跑一轮任务队列，把投递目录里的 .eml 连起来（邮件正文是 base64 的，这里只断言 ASCII 的头与链接）。</summary>
    private static async Task<string> AllMailAsync(AdminSite site)
    {
        await site.Site.Shell.Services.GetRequiredService<NetPress.Jobs.IJobRunner>().RunPendingAsync(cancellationToken: Ct);
        if (!Directory.Exists(site.Site.MailDirectory!))
        {
            return "";
        }

        var parts = new List<string>();
        foreach (var file in Directory.GetFiles(site.Site.MailDirectory!, "*.eml").Order(StringComparer.Ordinal))
        {
            parts.Add(await File.ReadAllTextAsync(file, Ct));
        }

        return string.Join("\n", parts);
    }

    /// <summary>投递目录里那封「你的账户」；没有为 <see langword="null"/>。</summary>
    private static async Task<string?> NewUserMailAsync(AdminSite site)
    {
        var all = await AllMailAsync(site);
        return all.Contains("X-NetPress-Mail: new-user", StringComparison.Ordinal) ? all : null;
    }

    [Fact]
    public async Task 密码不一致与登录名重复都回到页面并留住填过的值()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (mismatch, headers) = await FormAsync(
            site,
            NewPath,
            site.Admin,
            ("action", "save"),
            ("userName", "新人"),
            ("email", "newbie@example.com"),
            ("displayName", "新来的"),
            ("password", "trail-pass-7"),
            ("passwordConfirm", "trail-pass-8"));
        var rejected = await site.FormAsync(NewPath, mismatch, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains("两次输入不一致。", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"新人\"", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"newbie@example.com\"", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"新来的\"", rejected.Body, StringComparison.Ordinal);
        Assert.Null(await site.Site.Users.FindByNameAsync("新人", Ct));

        var (missing, headers2) = await FormAsync(site, NewPath, site.Admin, ("action", "save"), ("userName", "新人"), ("email", "newbie@example.com"));
        var empty = await site.FormAsync(NewPath, missing, site.Admin, headers2, Ct);
        Assert.Equal(StatusCodes.Status200OK, empty.StatusCode);
        Assert.Contains("设一个密码。", empty.Body, StringComparison.Ordinal);

        // 登录名重复：原因按 UserSaveResult.Messages 原样进汇总
        var (duplicate, headers3) = await FormAsync(
            site,
            NewPath,
            site.Admin,
            ("action", "save"),
            ("userName", "editor"),
            ("email", "another@example.com"),
            ("password", "trail-pass-7"),
            ("passwordConfirm", "trail-pass-7"));
        var taken = await site.FormAsync(NewPath, duplicate, site.Admin, headers3, Ct);
        Assert.Equal(StatusCodes.Status200OK, taken.StatusCode);
        Assert.Contains("np-errsum", taken.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"editor\"", taken.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"another@example.com\"", taken.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 编辑保存资料与角色()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = (await site.Site.Users.FindByNameAsync("author", Ct))!;
        var path = $"/admin/users/{author.Id}";
        var (fields, headers) = await FormAsync(
            site,
            path,
            site.Admin,
            ("action", "save"),
            ("email", "author2@example.com"),
            ("displayName", "林舟"),
            ("slug", "lin-zhou"),
            ("bio", "走过川西。"),
            ("roles.present", "1"),
            ("roles", "editor"),
            ("roles", "author"));
        var saved = await site.FormAsync(path, fields, site.Admin, headers, Ct);
        Redirected(saved);
        Assert.Equal("已保存。", Flash(saved).Text);
        Assert.Equal(path, PathOf(saved.Headers.Location));

        var after = (await site.Site.Users.GetAsync(author.Id, Ct))!;
        Assert.Equal("author", after.UserName);
        Assert.Equal("author2@example.com", after.Email);
        Assert.Equal("林舟", after.DisplayName);
        Assert.Equal("lin-zhou", after.Slug);
        Assert.Equal("走过川西。", after.Bio);
        Assert.Equal<string[]>([CoreRoles.Author, CoreRoles.Editor], [.. after.Roles.Order(StringComparer.Ordinal)]);
        Assert.True(after.Version > author.Version);
    }

    [Fact]
    public async Task 版本过时的提交回到页面给一句话()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = (await site.Site.Users.FindByNameAsync("author", Ct))!;
        var path = $"/admin/users/{author.Id}";
        var (fields, headers) = await FormAsync(site, path, site.Admin, ("action", "save"), ("email", "author@example.com"), ("displayName", "我的改动"), ("version", "0"));

        // 别人先改了一版（版本号涨到 1 以上）
        var bump = await site.Site.Users.SaveAsync(author.ToDraft() with { DisplayName = "别人的改动" }, cancellationToken: Ct);
        Assert.False(bump.Vetoed, string.Join("；", bump.Messages));

        var conflicted = await site.FormAsync(path, fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, conflicted.StatusCode);
        Assert.Contains("这个用户刚被人改过", conflicted.Body, StringComparison.Ordinal);
        Assert.Equal("别人的改动", (await site.Site.Users.GetAsync(author.Id, Ct))!.DisplayName);
    }

    [Fact]
    public async Task 只有users_promote能改角色()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        // 给编辑角色 users:list + users:edit，但不给 users:promote
        await using (var scope = site.Site.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleDirectory>();
            await roles.GrantAsync(CoreRoles.Editor, [Capabilities.UsersList, Capabilities.UsersEdit], Ct);
        }

        var author = (await site.Site.Users.FindByNameAsync("author", Ct))!;
        var path = $"/admin/users/{author.Id}";
        var page = await site.GetAsync(path, site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        // 角色只读：没有复选框，只有角色名与一句说明
        Assert.DoesNotContain("name=\"roles.present\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("你没有改角色的权限。", page.Body, StringComparison.Ordinal);
        Assert.Contains("<span class=\"pg-user__roles\">作者</span>", page.Body, StringComparison.Ordinal);
        // 没有 users:delete，所以也没有删除入口
        Assert.DoesNotContain("?delete=", page.Body, StringComparison.Ordinal);

        // 伪造 roles 字段也被丢掉：资料照常保存，角色不变
        var (fields, headers) = await FormAsync(site, path, site.Editor, ("action", "save"), ("email", "author@example.com"), ("displayName", "编辑改的名"), ("roles.present", "1"), ("roles", "administrator"));
        var saved = await site.FormAsync(path, fields, site.Editor, headers, Ct);
        Redirected(saved);
        var after = (await site.Site.Users.GetAsync(author.Id, Ct))!;
        Assert.Equal("编辑改的名", after.DisplayName);
        Assert.Equal(CoreRoles.Author, Assert.Single(after.Roles));
    }

    [Fact]
    public async Task 编辑自己时角色只读()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var admin = (await site.Site.Users.FindByNameAsync("admin", Ct))!;
        var path = $"/admin/users/{admin.Id}";
        var page = await site.GetAsync(path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.DoesNotContain("name=\"roles.present\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("不能改自己的角色。", page.Body, StringComparison.Ordinal);
        // 自己既不能删也不能在这里重置密码
        Assert.DoesNotContain("?delete=", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"newPassword\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("「个人资料」</a>里改。", page.Body, StringComparison.Ordinal);

        var (fields, headers) = await FormAsync(site, path, site.Admin, ("action", "save"), ("email", "admin@example.com"), ("displayName", "管理员本人"), ("roles.present", "1"), ("roles", "subscriber"));
        var saved = await site.FormAsync(path, fields, site.Admin, headers, Ct);
        Redirected(saved);
        var after = (await site.Site.Users.GetAsync(admin.Id, Ct))!;
        Assert.Equal("管理员本人", after.DisplayName);
        Assert.Equal(CoreRoles.Administrator, Assert.Single(after.Roles));
    }

    [Fact]
    public async Task 重置密码后新密码可用()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = (await site.Site.Users.FindByNameAsync("author", Ct))!;
        var path = $"/admin/users/{author.Id}";

        var (mismatch, headers) = await FormAsync(site, path, site.Admin, ("action", "password"), ("email", "author@example.com"), ("newPassword", "fresh-pass-9"), ("newPasswordConfirm", "fresh-pass-8"));
        var rejected = await site.FormAsync(path, mismatch, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains("两次输入不一致。", rejected.Body, StringComparison.Ordinal);
        Assert.NotNull(await CheckAuthorPasswordAsync(site, AdminSite.Password));

        var (weak, headers2) = await FormAsync(site, path, site.Admin, ("action", "password"), ("email", "author@example.com"), ("newPassword", "x"), ("newPasswordConfirm", "x"));
        var tooWeak = await site.FormAsync(path, weak, site.Admin, headers2, Ct);
        Assert.Equal(StatusCodes.Status200OK, tooWeak.StatusCode);
        Assert.Contains("np-errsum", tooWeak.Body, StringComparison.Ordinal);

        var (good, headers3) = await FormAsync(site, path, site.Admin, ("action", "password"), ("email", "author@example.com"), ("newPassword", "fresh-pass-9"), ("newPasswordConfirm", "fresh-pass-9"));
        var done = await site.FormAsync(path, good, site.Admin, headers3, Ct);
        Redirected(done);
        Assert.Equal("已重置密码。", Flash(done).Text);
        Assert.NotNull(await CheckAuthorPasswordAsync(site, "fresh-pass-9"));
        Assert.Null(await CheckAuthorPasswordAsync(site, AdminSite.Password));
    }

    [Fact]
    public async Task 更新用户时带着新密码一起重置()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = (await site.Site.Users.FindByNameAsync("author", Ct))!;
        var path = $"/admin/users/{author.Id}";

        // 页面照 user-edit.php：「设置新密码」+ 收起的密码区、藏起来的「重复新密码」、弱密码确认、会话「注销所有会话」
        var page = (await site.GetAsync(path, site.Admin, Ct)).Body;
        Assert.Contains(">设置新密码</button>", page, StringComparison.Ordinal);
        Assert.Contains("data-np-pw=\"np-user-new-password\"", page, StringComparison.Ordinal);
        Assert.Contains("data-np-pw-confirm=\"np-user-new-password\"", page, StringComparison.Ordinal);
        Assert.Contains("data-np-pw-weak=\"np-user-new-password\"", page, StringComparison.Ordinal);
        Assert.Contains("注销所有会话", page, StringComparison.Ordinal);
        Assert.Contains($"data-np-sessions-user=\"{author.Id}\"", page, StringComparison.Ordinal);

        // 两次不一致：密码不改、资料也不存
        var (mismatch, headers) = await FormAsync(site, path, site.Admin, ("action", "save"), ("email", "author@example.com"), ("displayName", "改了名字"), ("newPassword", "fresh-pass-9"), ("newPasswordConfirm", "fresh-pass-8"));
        var rejected = await site.FormAsync(path, mismatch, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains("两次输入不一致。", rejected.Body, StringComparison.Ordinal);
        Assert.NotEqual("改了名字", (await site.Site.Users.GetAsync(author.Id, Ct))!.DisplayName);

        var (good, headers2) = await FormAsync(site, path, site.Admin, ("action", "save"), ("email", "author@example.com"), ("displayName", "改了名字"), ("newPassword", "fresh-pass-9"), ("newPasswordConfirm", "fresh-pass-9"));
        Redirected(await site.FormAsync(path, good, site.Admin, headers2, Ct));
        Assert.NotNull(await CheckAuthorPasswordAsync(site, "fresh-pass-9"));
        Assert.Equal("改了名字", (await site.Site.Users.GetAsync(author.Id, Ct))!.DisplayName);
    }

    [Fact]
    public async Task 锁定的用户可以解锁()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = (await site.Site.Users.FindByNameAsync("author", Ct))!;
        var path = $"/admin/users/{author.Id}";
        await using (var scope = site.Site.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<UserRecord>>();
            var now = TimeProvider.System.GetUtcNow();
            var account = await manager.FindByIdAsync(author.Id.ToString(CultureInfo.InvariantCulture));
            Assert.NotNull(account);
            Assert.True((await manager.AccessFailedAsync(account)).Succeeded);
            Assert.True((await manager.SetLockoutEndDateAsync(account, now.AddMinutes(15))).Succeeded);
        }

        var locked = await site.GetAsync(path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, locked.StatusCode);
        Assert.Contains("已锁定", locked.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"unlock\"", locked.Body, StringComparison.Ordinal);
        Assert.Null(await CheckAuthorPasswordAsync(site, AdminSite.Password));

        var (fields, headers) = await FormAsync(site, path, site.Admin, ("action", "unlock"), ("email", "author@example.com"));
        var unlocked = await site.FormAsync(path, fields, site.Admin, headers, Ct);
        Redirected(unlocked);
        Assert.Equal("已解锁。", Flash(unlocked).Text);
        Assert.False((await site.Site.Users.GetAsync(author.Id, Ct))!.IsLockedOut);
        Assert.NotNull(await CheckAuthorPasswordAsync(site, AdminSite.Password));

        var normal = await site.GetAsync(path, site.Admin, Ct);
        Assert.DoesNotContain("value=\"unlock\"", normal.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有能力的人打不开()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = (await site.Site.Users.FindByNameAsync("author", Ct))!;
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(NewPath, site.Editor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(NewPath, site.Subscriber, Ct)).StatusCode);
        var forbidden = await site.GetAsync($"/admin/users/{author.Id}", site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        Assert.Contains("没有权限打开这一页", forbidden.Body, StringComparison.Ordinal);
        Assert.Contains("编辑用户", forbidden.Body, StringComparison.Ordinal);
    }

    private static async Task<User?> CheckAuthorPasswordAsync(AdminSite site, string password)
    {
        // 每次登录是独立请求，不能沿用测试夹具长期作用域里跟踪的旧账户。
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IUserDirectory>().CheckPasswordAsync("author", password, Ct);
    }

    private static async Task<(List<KeyValuePair<string, string>> Fields, Dictionary<string, string> Headers)> FormAsync(AdminSite site, string path, ClaimsPrincipal user, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(path, user, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var handler = HandlerPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var list = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token) };
        if (handler.Length > 0)
        {
            list.Add(new KeyValuePair<string, string>("_handler", handler));
        }

        if (fields.All(static f => f.Name != "version") && VersionPattern().Match(page.Body) is { Success: true } version)
        {
            list.Add(new KeyValuePair<string, string>("version", version.Groups[1].Value));
        }

        list.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return (list, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie });
    }

    /// <summary>Location 头的路径部分（Blazor 的跳转给绝对地址）。</summary>
    private static string PathOf(Microsoft.Extensions.Primitives.StringValues location) =>
        Uri.TryCreate(location.ToString(), UriKind.Absolute, out var uri) ? uri.PathAndQuery : location.ToString();

    /// <summary>断言是 302；不是就把页面上的错误汇总带进失败信息。</summary>
    private static void Redirected(Testing.TestResponse response)
    {
        if (response.StatusCode == StatusCodes.Status302Found)
        {
            return;
        }

        var summary = Regex.Match(response.Body, "<ul class=\"np-errsum__list\">(.*?)</ul>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Fail($"期望 302，实际 {response.StatusCode}：{Regex.Replace(summary, "<[^>]+>", " ").Trim()}");
    }

    private static (string Tone, string Text) Flash(Testing.TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();

    [GeneratedRegex("name=\"version\" value=\"([0-9]+)\"")]
    private static partial Regex VersionPattern();
}
